using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

static class AdminRoutes
{
    public static void MapAdmin(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin").RequireAuthorization("Admin");
        group.MapGet("/rates", async (Db db) => Results.Ok(await db.Rates(false)));
        group.MapPost("/rates/delete", async Task<IResult> (RateDeleteInput input, Db db, ParkingEventBus bus) => {
            try {
                await db.DeleteOldRate(input.Id);
                bus.Publish("rates", "Đã xóa mức giá cũ");
                return Results.Ok(new { success = true });
            }
            catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
        });
        group.MapPost("/lanes", async Task<IResult> (LaneCreateInput input, Db db, ParkingEventBus bus) => {
            try {
                var lane = await db.CreateLane(input);
                bus.Publish("lanes", "Đã thêm luồng kiểm soát mới");
                return Results.Ok(lane);
            }
            catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
        });
        group.MapPost("/lanes/delete", async Task<IResult> (LaneDeleteInput input, Db db, ParkingEventBus bus) => {
            try {
                await db.DeleteLane(input.Id);
                bus.Publish("lanes", "Đã xóa luồng kiểm soát");
                return Results.Ok(new { success = true });
            }
            catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
        });
        group.MapPost("/lot-capacity", async Task<IResult> (LotCapacityInput input, Db db, ParkingEventBus bus) => {
            try {
                var result = await db.UpdateLotCapacity(input);
                bus.Publish("capacity", "Sức chứa bãi xe vừa cập nhật");
                return Results.Ok(result);
            }
            catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
            catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
            catch (SqlException e) when (e.Number is 2601 or 2627 or 547 or 1205) {
                return Results.Conflict(new { message = "Dữ liệu vị trí vừa thay đổi hoặc đang có ràng buộc vé. Vui lòng thử lại." });
            }
        });
        group.MapPost("/{resource}", async Task<IResult> (string resource, AdminInput input, Db db, ClaimsPrincipal user, ParkingEventBus bus) => {
            try {
                await db.Save(resource, input, int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!));
                bus.Publish(resource, "Dữ liệu quản trị vừa cập nhật");
                return Results.Ok(new {success=true});
            }
            catch(ArgumentException e) { return Results.BadRequest(new {message=e.Message}); }
            catch(SqlException e) when(e.Number is 2601 or 2627 or 547 or 1205) {
                return Results.Conflict(new {message="Mã đã tồn tại hoặc dữ liệu vừa thay đổi. Vui lòng kiểm tra lại."});
            }
        });
    }
}

record AdminInput(int Id=0, string? Code=null, string? Name=null, string? Role=null,
    string? Password=null, bool Active=true, string? Location=null, int LotId=0,
    string? Type=null, decimal? Amount=null, string? Unit=null, int? Step=null);
record LotCapacityInput(int LotId, int XeMay, int XeDap, int OTo);

sealed partial class Db
{
    public static string Stamp(string hash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash)));

    public async Task<List<object>> Rates(bool onlyActive = false)
    {
        var rows=new List<object>();
        await using var c=await Open();
        await using var q=new SqlCommand("""
            SELECT l.MaLoai,l.TenLoai,b.DonGiaTheoGio,b.HieuLucTu,b.HieuLucDen,b.DangApDung,b.MaBangGia,
                   ISNULL(b.DonViTinh,'GIO'), ISNULL(b.ChuKySo,1)
            FROM dbo.BangGia b JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien=b.MaLoaiPhuongTien
            WHERE ISNULL(b.DaAn,0)=0 AND (@onlyActive=0 OR b.DangApDung=1)
            ORDER BY b.DangApDung DESC,b.HieuLucTu DESC,b.MaBangGia DESC
            """,c);
        q.Parameters.Add("@onlyActive", SqlDbType.Bit).Value = onlyActive;
        await using var r=await q.ExecuteReaderAsync();
        while(await r.ReadAsync()) rows.Add(new {type=r.GetString(0),name=r.GetString(1),
            amount=r.GetDecimal(2),start=r.GetDateTime(3),end=r.IsDBNull(4)?(DateTime?)null:r.GetDateTime(4),
            active=r.GetBoolean(5),id=r.GetInt32(6),unit=r.GetString(7),step=r.GetInt32(8)});
        return rows;
    }

    public async Task DeleteOldRate(int rateId)
    {
        if (rateId <= 0) throw new ArgumentException("Mã bảng giá không hợp lệ.");
        await using var c = await Open();
        await using var q = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.BangGia WHERE MaBangGia=@id AND DangApDung=1)
                THROW 50001, N'Không thể xóa mức giá đang áp dụng.', 1;
            IF EXISTS (SELECT 1 FROM dbo.VeGiuXe WHERE MaBangGia=@id)
                UPDATE dbo.BangGia SET DaAn=1 WHERE MaBangGia=@id AND DangApDung=0;
            ELSE
                DELETE FROM dbo.BangGia WHERE MaBangGia=@id AND DangApDung=0;
            """, c);
        q.Parameters.Add("@id", SqlDbType.Int).Value = rateId;
        try
        {
            var affected = await q.ExecuteNonQueryAsync();
            if (affected <= 0) throw new ArgumentException("Không tìm thấy mức giá cũ để xóa.");
        }
        catch (SqlException e) when (e.Number == 50001)
        {
            throw new ArgumentException("Không thể xóa mức giá đang áp dụng.");
        }
    }

    public async Task Save(string resource, AdminInput d, int actor)
    {
        var code=d.Code?.Trim()??"";
        var name=d.Name?.Trim()??"";
        static void Check(bool ok,string msg="Dữ liệu không hợp lệ.") {
            if(!ok) throw new ArgumentException(msg);
        }
        Check(d.Id>=0);
        await using var c=await Open();
        await using var q=c.CreateCommand();
        q.Parameters.Add("@id",SqlDbType.Int).Value=d.Id;
        q.Parameters.Add("@active",SqlDbType.Bit).Value=d.Active;
        q.Parameters.AddWithValue("@name",name);
        q.Parameters.AddWithValue("@code",code);
        q.Parameters.AddWithValue("@type",d.Type??"");
        switch(resource) {
            case "users":
                Check(d.Id!=actor,"Không thể sửa tài khoản đang đăng nhập.");
                Check(name.Length is >0 and <=150 && (d.Role is "NHAN_VIEN" or "QUAN_TRI_VIEN"));
                Check(d.Id>0 || Regex.IsMatch(code,@"^[a-zA-Z0-9_.-]{3,100}$"),"Tên đăng nhập cần 3–100 ký tự chữ không dấu, số, dấu chấm, gạch dưới hoặc gạch ngang.");
                string? hash=null;
                if(d.Id==0 || !string.IsNullOrEmpty(d.Password)){
                    Check(!string.IsNullOrWhiteSpace(d.Password) && d.Password.Length is >=10 and <=128,"Mật khẩu cần 10–128 ký tự.");
                    var salt=RandomNumberGenerator.GetBytes(16);
                    var key=Rfc2898DeriveBytes.Pbkdf2(d.Password!,salt,600000,HashAlgorithmName.SHA256,32);
                    hash=$"PBKDF2-SHA256$600000${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
                }
                q.Parameters.Add("@hash",SqlDbType.NVarChar,500).Value=(object?)hash??DBNull.Value;
                q.Parameters.AddWithValue("@role",d.Role!);
                q.CommandText=d.Id==0 ?
                    "INSERT dbo.NguoiDung(TenDangNhap,HoTen,MatKhauHash,DangHoatDong,MaVaiTro) SELECT @code,@name,@hash,@active,MaVaiTro FROM dbo.VaiTro WHERE TenVaiTro=@role" :
                    "UPDATE dbo.NguoiDung SET HoTen=@name,MatKhauHash=COALESCE(@hash,MatKhauHash),DangHoatDong=@active,MaVaiTro=(SELECT MaVaiTro FROM dbo.VaiTro WHERE TenVaiTro=@role) WHERE MaNguoiDung=@id";
                break;
            case "lots":
                Check(name.Length is >0 and <=150 && (d.Location??"").Length<=250);
                Check(d.Id>0 || Regex.IsMatch(code,@"^[A-Za-z0-9_-]{1,20}$"),"Kiểm tra mã bãi.");
                q.Parameters.AddWithValue("@location",d.Location?.Trim()??"");
                q.CommandText=d.Id==0 ?
                    """
                    INSERT dbo.BaiGiuXe(MaBai,TenBai,ViTri,DangHoatDong) VALUES(@code,@name,@location,@active);
                    DECLARE @newLotId INT = SCOPE_IDENTITY();
                    INSERT dbo.LuongKiemSoat(MaBaiGiuXe, TenLuong, Chieu) VALUES
                        (@newLotId, N'Luồng vào 1', 'VAO'),
                        (@newLotId, N'Luồng vào 2', 'VAO'),
                        (@newLotId, N'Luồng ra 1', 'RA'),
                        (@newLotId, N'Luồng ra 2', 'RA');
                    """ :
                    "UPDATE dbo.BaiGiuXe SET TenBai=@name,ViTri=@location,DangHoatDong=@active WHERE MaBaiGiuXe=@id";
                break;
            case "slots":
                Check(d.Id>0 || Regex.IsMatch(code,@"^[A-Za-z0-9_-]{1,30}$"),"Kiểm tra mã vị trí.");
                q.Parameters.AddWithValue("@lot",d.LotId);
                q.CommandText=d.Id==0 ?
                    "INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri) SELECT @lot,MaLoaiPhuongTien,@code FROM dbo.LoaiPhuongTien WHERE MaLoai=@type" :
                    "UPDATE dbo.ViTriGiuXe SET TrangThai=CASE WHEN @active=1 THEN 'TRONG' ELSE 'BAO_TRI' END WHERE MaViTri=@id AND TrangThai=CASE WHEN @active=1 THEN 'BAO_TRI' ELSE 'TRONG' END";
                break;
            case "rates":
                Check(d.Amount is >=0 and <=9999999999m && decimal.Truncate(d.Amount.Value)==d.Amount.Value,"Đơn giá phải là số nguyên không âm.");
                var unitCode=(d.Unit??"GIO").Trim().ToUpperInvariant();
                Check(unitCode is "GIO" or "PHUT" or "GIAY" or "NGAY" or "MOC_0H","Đơn vị tính không hợp lệ.");
                var stepVal=unitCode=="MOC_0H" ? 1 : (d.Step ?? 1);
                Check(stepVal is >=1 and <=10000,"Số chu kỳ phải là số nguyên từ 1 đến 10.000.");
                q.Parameters.AddWithValue("@amount",d.Amount!.Value);
                q.Parameters.Add("@unit",SqlDbType.VarChar,10).Value=unitCode;
                q.Parameters.Add("@step",SqlDbType.Int).Value=stepVal;
                q.CommandText="""
                    DECLARE @t int=(SELECT MaLoaiPhuongTien FROM dbo.LoaiPhuongTien WITH(UPDLOCK,HOLDLOCK) WHERE MaLoai=@type);
                    DECLARE @now datetime2=SYSDATETIME();
                    IF @t IS NOT NULL AND @id=ISNULL((SELECT MAX(MaBangGia) FROM dbo.BangGia WHERE MaLoaiPhuongTien=@t AND DangApDung=1),0)
                    BEGIN
                        UPDATE dbo.BangGia SET DangApDung=0,HieuLucDen=@now WHERE MaLoaiPhuongTien=@t AND DangApDung=1;
                        INSERT dbo.BangGia(MaLoaiPhuongTien,DonGiaTheoGio,DonViTinh,ChuKySo,HieuLucTu) VALUES(@t,@amount,@unit,@step,@now);
                    END
                    """;
                break;
            default: throw new ArgumentException("Chức năng không hợp lệ.");
        }
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        q.Transaction=tx;
        Check(await q.ExecuteNonQueryAsync()>0,"Dữ liệu đã thay đổi hoặc không thể cập nhật. Hãy tải lại trang.");
        await tx.CommitAsync();
    }

    public async Task<object> UpdateLotCapacity(LotCapacityInput input)
    {
        if (input.LotId <= 0) throw new ArgumentException("Bãi xe không hợp lệ.");
        if (input.XeMay is < 0 or > 500 || input.XeDap is < 0 or > 500 || input.OTo is < 0 or > 500)
            throw new ArgumentException("Số lượng vị trí mỗi loại xe phải từ 0 đến 500.");

        await using var c = await Open();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            string? lotCode;
            await using (var q = new SqlCommand("SELECT MaBai FROM dbo.BaiGiuXe WITH(UPDLOCK,HOLDLOCK) WHERE MaBaiGiuXe=@id", c, tx))
            {
                q.Parameters.Add("@id", SqlDbType.Int).Value = input.LotId;
                lotCode = await q.ExecuteScalarAsync() as string;
            }
            if (string.IsNullOrWhiteSpace(lotCode))
                throw new ArgumentException("Không tìm thấy bãi xe.");

            var lotPrefix = lotCode.StartsWith("BAI_", StringComparison.OrdinalIgnoreCase) && lotCode.Length > 4
                ? lotCode[4..]
                : lotCode;
            lotPrefix = Regex.Replace(lotPrefix.ToUpperInvariant(), @"[^A-Z0-9]", "");
            if (string.IsNullOrEmpty(lotPrefix)) lotPrefix = "B" + input.LotId;
            if (lotPrefix.Length > 10) lotPrefix = lotPrefix[..10];

            var existingCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var q = new SqlCommand("SELECT KyHieuViTri FROM dbo.ViTriGiuXe WHERE MaBaiGiuXe=@id", c, tx))
            {
                q.Parameters.Add("@id", SqlDbType.Int).Value = input.LotId;
                await using var r = await q.ExecuteReaderAsync();
                while (await r.ReadAsync()) existingCodes.Add(r.GetString(0));
            }

            var plan = new (string Code, string Prefix, string Label, int Target)[]
            {
                ("XE_MAY", "XM", "Xe máy", input.XeMay),
                ("XE_DAP", "XD", "Xe đạp", input.XeDap),
                ("O_TO", "OTO", "Ô tô", input.OTo)
            };

            int addedTotal = 0, removedTotal = 0;

            foreach (var item in plan)
            {
                int typeId;
                await using (var q = new SqlCommand("SELECT MaLoaiPhuongTien FROM dbo.LoaiPhuongTien WHERE MaLoai=@t", c, tx))
                {
                    q.Parameters.Add("@t", SqlDbType.VarChar, 20).Value = item.Code;
                    var obj = await q.ExecuteScalarAsync();
                    if (obj is null) continue;
                    typeId = Convert.ToInt32(obj);
                }

                int currentCount;
                await using (var q = new SqlCommand("SELECT COUNT(*) FROM dbo.ViTriGiuXe WHERE MaBaiGiuXe=@lot AND MaLoaiPhuongTien=@t", c, tx))
                {
                    q.Parameters.Add("@lot", SqlDbType.Int).Value = input.LotId;
                    q.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                    currentCount = Convert.ToInt32(await q.ExecuteScalarAsync());
                }

                if (item.Target > currentCount)
                {
                    int toAdd = item.Target - currentCount;
                    int seq = 1;
                    for (int k = 0; k < toAdd; k++)
                    {
                        string newCode;
                        do
                        {
                            newCode = $"{lotPrefix}-{item.Prefix}-{seq:00}";
                            seq++;
                        } while (existingCodes.Contains(newCode));

                        existingCodes.Add(newCode);
                        await using var ins = new SqlCommand(
                            "INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri,TrangThai) VALUES(@lot,@t,@code,'TRONG')", c, tx);
                        ins.Parameters.Add("@lot", SqlDbType.Int).Value = input.LotId;
                        ins.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                        ins.Parameters.Add("@code", SqlDbType.VarChar, 30).Value = newCode;
                        await ins.ExecuteNonQueryAsync();
                        addedTotal++;
                    }
                }
                else if (item.Target < currentCount)
                {
                    int toRemove = currentCount - item.Target;
                    var deletableIds = new List<int>();
                    await using (var q = new SqlCommand("""
                        SELECT v.MaViTri
                        FROM dbo.ViTriGiuXe v
                        WHERE v.MaBaiGiuXe=@lot
                          AND v.MaLoaiPhuongTien=@t
                          AND v.TrangThai <> 'DANG_SU_DUNG'
                          AND NOT EXISTS (SELECT 1 FROM dbo.VeGiuXe ve WHERE ve.MaViTri = v.MaViTri)
                        ORDER BY v.MaViTri DESC
                        """, c, tx))
                    {
                        q.Parameters.Add("@lot", SqlDbType.Int).Value = input.LotId;
                        q.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                        await using var r = await q.ExecuteReaderAsync();
                        while (await r.ReadAsync()) deletableIds.Add(r.GetInt32(0));
                    }

                    if (deletableIds.Count < toRemove)
                        throw new ArgumentException($"Không thể giảm {item.Label} xuống {item.Target} vị trí vì hiện chỉ có {deletableIds.Count} vị trí trống chưa phát sinh vé có thể xóa (cần xóa {toRemove}).");

                    for (int k = 0; k < toRemove; k++)
                    {
                        await using var del = new SqlCommand("DELETE FROM dbo.ViTriGiuXe WHERE MaViTri=@id", c, tx);
                        del.Parameters.Add("@id", SqlDbType.Int).Value = deletableIds[k];
                        await del.ExecuteNonQueryAsync();
                        removedTotal++;
                    }
                }
            }

            await tx.CommitAsync();
            return new
            {
                success = true,
                added = addedTotal,
                removed = removedTotal,
                total = input.XeMay + input.XeDap + input.OTo,
                message = $"Đã cập nhật tổng vị trí bãi xe (thêm {addedTotal}, bớt {removedTotal})."
            };
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<List<object>> Lanes(int? lotId = null, string? direction = null)
    {
        var dir = (direction ?? "").Trim().ToUpperInvariant();
        if (dir is not ("VAO" or "RA")) dir = "";
        var rows = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT l.MaLuong, l.MaBaiGiuXe, b.TenBai, l.TenLuong, l.Chieu, l.DangHoatDong
            FROM dbo.LuongKiemSoat l
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = l.MaBaiGiuXe
            WHERE ISNULL(l.DaAn, 0) = 0
              AND (@lotId IS NULL OR l.MaBaiGiuXe = @lotId)
              AND (@dir = '' OR l.Chieu = @dir)
            ORDER BY l.MaBaiGiuXe, CASE WHEN l.Chieu = 'VAO' THEN 0 ELSE 1 END, l.MaLuong
            """, c);
        q.Parameters.Add("@lotId", SqlDbType.Int).Value = (object?)lotId ?? DBNull.Value;
        q.Parameters.Add("@dir", SqlDbType.VarChar, 10).Value = dir;
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(new
            {
                id = r.GetInt32(0),
                lotId = r.GetInt32(1),
                lotName = r.GetString(2),
                name = r.GetString(3),
                direction = r.GetString(4),
                active = r.GetBoolean(5)
            });
        return rows;
    }

    public async Task<object> CreateLane(LaneCreateInput input)
    {
        if (input.LotId <= 0) throw new ArgumentException("Vui lòng chọn bãi xe hợp lệ.");
        var name = (input.Name ?? "").Trim();
        var dir = (input.Direction ?? "").Trim().ToUpperInvariant();
        if (dir is not ("VAO" or "RA"))
            throw new ArgumentException("Loại luồng phải là VAO (luồng vào) hoặc RA (luồng ra).");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
            throw new ArgumentException("Tên luồng cần từ 1 đến 80 ký tự.");

        await using var c = await Open();
        await using var q = new SqlCommand("""
            IF NOT EXISTS (SELECT 1 FROM dbo.BaiGiuXe WHERE MaBaiGiuXe=@lot)
                THROW 50002, N'Không tìm thấy bãi xe.', 1;
            INSERT dbo.LuongKiemSoat(MaBaiGiuXe, TenLuong, Chieu, DangHoatDong, DaAn)
            OUTPUT INSERTED.MaLuong
            VALUES(@lot, @name, @dir, 1, 0);
            """, c);
        q.Parameters.Add("@lot", SqlDbType.Int).Value = input.LotId;
        q.Parameters.Add("@name", SqlDbType.NVarChar, 80).Value = name;
        q.Parameters.Add("@dir", SqlDbType.VarChar, 10).Value = dir;
        try
        {
            var newId = Convert.ToInt32(await q.ExecuteScalarAsync());
            return new { success = true, id = newId, lotId = input.LotId, name, direction = dir };
        }
        catch (SqlException e) when (e.Number == 50002)
        {
            throw new ArgumentException("Không tìm thấy bãi xe.");
        }
    }

    public async Task DeleteLane(int laneId)
    {
        if (laneId <= 0) throw new ArgumentException("Mã luồng không hợp lệ.");
        await using var c = await Open();
        await using var q = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.VeGiuXe WHERE MaLuongVao=@id OR MaLuongRa=@id)
                UPDATE dbo.LuongKiemSoat SET DaAn=1, DangHoatDong=0 WHERE MaLuong=@id AND ISNULL(DaAn,0)=0;
            ELSE
                DELETE FROM dbo.LuongKiemSoat WHERE MaLuong=@id;
            """, c);
        q.Parameters.Add("@id", SqlDbType.Int).Value = laneId;
        var affected = await q.ExecuteNonQueryAsync();
        if (affected <= 0) throw new ArgumentException("Không tìm thấy luồng cần xóa.");
    }
}

record RateDeleteInput(int Id);
record LaneCreateInput(int LotId, string? Name, string? Direction);
record LaneDeleteInput(int Id);
