using System.Collections.Concurrent;
using System.Data;
using System.Threading.Channels;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Data.SqlClient;
using QRCoder;

var builder = WebApplication.CreateBuilder(args);
var cs = builder.Configuration.GetConnectionString("ParkingDb")!;
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "NTU.SmartParking";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.LoginPath = "/login.html";
    o.AccessDeniedPath = "/forbidden.html";
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.Events = new CookieAuthenticationEvents
    {
        OnValidatePrincipal = async context =>
        {
            var principal = context.Principal!;
            var db = context.HttpContext.RequestServices.GetRequiredService<Db>();
            var current = await db.Login(principal.Identity!.Name!);
            if (current is null || !current.Active || !principal.IsInRole(current.Role)
                || current.Id.ToString() != principal.FindFirstValue(ClaimTypes.NameIdentifier)
                || Db.Stamp(current.Hash) != principal.FindFirstValue("stamp"))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync();
            }
        },
        OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; },
        OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; }
    };
});
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("Staff", p => p.RequireRole("QUAN_TRI_VIEN", "NHAN_VIEN"));
    o.AddPolicy("Admin", p => p.RequireRole("QUAN_TRI_VIEN"));
});
builder.Services.AddAntiforgery();
builder.Services.AddSingleton(new Db(cs));
builder.Services.AddSingleton<ParkingEventBus>();
var alprBaseUrl = builder.Configuration["AlprService:BaseUrl"] ?? "http://127.0.0.1:8000";
var alprTimeout = builder.Configuration.GetValue<int?>("AlprService:TimeoutSeconds") ?? 60;
builder.Services.AddHttpClient<AlprClient>(client =>
{
    client.BaseAddress = new Uri(alprBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(alprTimeout, 10, 180));
});

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/api/auth/login", async (LoginDto dto, Db db, HttpContext ctx) =>
{
    var u = await db.Login(dto.Username);
    if (u is null || !u.Active || !PasswordUtil.Verify(dto.Password, u.Hash))
        return Results.Json(new { message = "Tên đăng nhập hoặc mật khẩu không đúng." }, statusCode: 401);

    var claims = new[]
    {
        new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()),
        new Claim(ClaimTypes.Name, u.Username),
        new Claim("stamp", Db.Stamp(u.Hash)),
        new Claim("fullName", u.FullName),
        new Claim(ClaimTypes.Role, u.Role)
    };
    await ctx.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = dto.Remember });
    return Results.Ok(new { success = true, fullName = u.FullName, role = u.Role });
});

app.MapPost("/api/auth/logout", async (HttpContext c) =>
{
    await c.SignOutAsync();
    return Results.Ok(new { success = true });
}).RequireAuthorization();

app.MapGet("/api/auth/me", (ClaimsPrincipal u) =>
{
    if (u.Identity?.IsAuthenticated != true) return Results.Unauthorized();
    return Results.Ok(new
    {
        username = u.Identity.Name,
        fullName = u.FindFirst("fullName")?.Value,
        role = u.FindFirst(ClaimTypes.Role)?.Value
    });
});

app.MapPost("/api/auth/change-password", async (ChangePasswordDto dto, ClaimsPrincipal user, Db db, HttpContext ctx) =>
{
    var id = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    try
    {
        var newHash = await db.ChangePassword(id, dto.CurrentPassword ?? "", dto.NewPassword ?? "");
        var auth = await ctx.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, id.ToString()),
            new Claim(ClaimTypes.Name, user.Identity!.Name!),
            new Claim("stamp", Db.Stamp(newHash)),
            new Claim("fullName", user.FindFirst("fullName")?.Value ?? ""),
            new Claim(ClaimTypes.Role, user.FindFirst(ClaimTypes.Role)?.Value ?? "")
        };
        await ctx.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
            new AuthenticationProperties { IsPersistent = auth.Properties?.IsPersistent ?? false });
        return Results.Ok(new { success = true, message = "Đổi mật khẩu thành công." });
    }
    catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
}).RequireAuthorization();

app.MapGet("/api/dashboard", async (Db db) => Results.Ok(await db.Dashboard())).RequireAuthorization("Staff");
app.MapGet("/api/lots", async (Db db) => Results.Ok(await db.Lots())).RequireAuthorization("Staff");
app.MapGet("/api/lanes", async (int? lotId, string? direction, Db db) => Results.Ok(await db.Lanes(lotId, direction))).RequireAuthorization("Staff");
app.MapGet("/api/slots", async (int? lotId, string? type, Db db) => Results.Ok(await db.Slots(lotId, type))).RequireAuthorization("Staff");
app.MapGet("/api/vehicles/types", async (Db db) => Results.Ok(await db.Types())).RequireAuthorization("Staff");
app.MapGet("/api/rates", async (ClaimsPrincipal user, Db db) => Results.Ok(await db.Rates(!user.IsInRole("ADMIN")))).RequireAuthorization("Staff");

app.MapGet("/api/token", (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery af) =>
    Results.Ok(new { token = af.GetAndStoreTokens(ctx).RequestToken })).RequireAuthorization("Staff");

app.MapGet("/api/ocr/health", async (AlprClient alpr, IConfiguration cfg, CancellationToken ct) =>
{
    var ready = await alpr.CheckHealthAsync(ct);
    return Results.Ok(new
    {
        ready,
        serviceUrl = cfg["AlprService:BaseUrl"] ?? "http://127.0.0.1:8000"
    });
}).RequireAuthorization("Staff");

app.MapPost("/api/ocr", async (IFormFile image, AlprClient alpr, Db db, CancellationToken ct) =>
{
    if (image is null || image.Length == 0) return Results.BadRequest(new { message = "Chọn ảnh biển số trước." });
    var ext = Path.GetExtension(image.FileName).ToLowerInvariant();
    if (!new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }.Contains(ext))
        return Results.BadRequest(new { message = "Định dạng ảnh không hỗ trợ (chỉ nhận JPG, PNG, WEBP, BMP)." });
    if (image.Length > 8 * 1024 * 1024) return Results.BadRequest(new { message = "Ảnh tối đa 8 MB." });

    try
    {
        var activePlates = await db.ActivePlateList();
        await using var stream = image.OpenReadStream();
        var ai = await alpr.RecognizeAsync(stream, image.FileName, image.ContentType, activePlates, ct);
        var plateText = !string.IsNullOrWhiteSpace(ai.FinalPlate)
            ? ai.FinalPlate
            : (!string.IsNullOrWhiteSpace(ai.PostProcessedPlate) ? ai.PostProcessedPlate : ai.RawOcr);
        var success = ai.Detected && !string.IsNullOrWhiteSpace(plateText);
        var suggestedType = ai.VehicleTypeCode switch
        {
            "LP03" => "O_TO",
            "LP01" => "XE_MAY",
            _ => (string?)null
        };
        return Results.Ok(new
        {
            success,
            detected = ai.Detected,
            plateText = plateText ?? "",
            rawOcr = ai.RawOcr ?? "",
            confidence = Math.Round(ai.Confidence / 100.0, 4),
            confidencePercent = Math.Round(ai.Confidence, 1),
            latencyMs = ai.LatencyMs,
            suggestedVehicleType = suggestedType,
            dualCandidates = ai.DualCandidates ?? new List<string>(),
            topCandidates = ai.TopCandidates ?? new List<AlprCandidateDto>(),
            cropImageBase64 = ai.CropImageBase64,
            annotatedImageBase64 = ai.AnnotatedImageBase64,
            message = success
                ? "Nhận diện thành công. Vui lòng kiểm tra lại biển số trước khi tạo vé."
                : "Không phát hiện được biển số rõ nét trong ảnh. Hãy thử ảnh rõ hơn hoặc nhập tay."
        });
    }
    catch (HttpRequestException)
    {
        return Results.Json(
            new { success = false, message = "Không kết nối được dịch vụ quét biển số (cổng 8000). Hãy chạy start_smartparking.bat trước." },
            statusCode: 503);
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
        return Results.Json(
            new { success = false, message = "Quét biển số xử lý quá thời gian (60 giây). Lần chạy đầu có thể đang tải mô hình." },
            statusCode: 504);
    }
    catch (Exception e)
    {
        return Results.Problem(title: "Lỗi quét biển số", detail: e.Message, statusCode: 500);
    }
}).RequireAuthorization("Staff");

app.MapPost("/api/intake", async (IntakeDto d, ClaimsPrincipal user, Db db, ParkingEventBus bus) =>
{
    var id = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    try
    {
        var res = await db.Intake(d.Type, d.Identity, id, d.LotId, d.LaneId);
        bus.Publish("intake", $"Xe {d.Identity} vừa vào bãi");
        return Results.Ok(res);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
    catch (SqlException e) when (e.Number is 2601 or 2627 or 547 or 1205)
    {
        return Results.Conflict(new { message = "Dữ liệu vừa thay đổi hoặc bị trùng lặp. Vui lòng thử lại." });
    }
}).RequireAuthorization("Staff");

app.MapGet("/api/tickets/active", async (Db db) => Results.Ok(await db.ActiveTickets())).RequireAuthorization("Staff");

app.MapGet("/api/checkout/preview", async (string? query, Db db) =>
{
    try
    {
        var preview = await db.CheckoutPreview(query ?? "");
        return preview is null
            ? Results.NotFound(new { message = "Không tìm thấy vé đang gửi theo mã vé hoặc biển số này." })
            : Results.Ok(preview);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
}).RequireAuthorization("Staff");

app.MapPost("/api/checkout", async (CheckoutDto d, ClaimsPrincipal user, Db db, ParkingEventBus bus) =>
{
    var id = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    try
    {
        var res = await db.Checkout(d.TicketCode, id, d.PaymentMethod, d.LaneId);
        bus.Publish("checkout", $"Vé {d.TicketCode} vừa trả xe");
        return Results.Ok(res);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
    catch (SqlException e) when (e.Number is 2601 or 2627 or 547 or 1205)
    {
        return Results.Conflict(new { message = "Vé vừa được xử lý hoặc dữ liệu đang bận. Vui lòng kiểm tra lại." });
    }
}).RequireAuthorization("Staff");

app.MapGet("/api/reports/daily", async (Db db) => Results.Ok(await db.DailyReport())).RequireAuthorization("Admin");
app.MapGet("/api/admin/users", async (Db db) => Results.Ok(await db.Users())).RequireAuthorization("Admin");

app.MapGet("/api/tickets/history", async (string? status, string? search, string? date, Db db) =>
    Results.Ok(await db.TicketHistory(status, search, date))).RequireAuthorization("Staff");

app.MapGet("/api/events/stream", async (HttpContext ctx, ParkingEventBus bus, CancellationToken ct) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";

    var (subId, reader) = bus.Subscribe();
    try
    {
        await ctx.Response.WriteAsync(": connected\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pingCts.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                if (await reader.WaitToReadAsync(pingCts.Token))
                {
                    while (reader.TryRead(out var payload))
                    {
                        await ctx.Response.WriteAsync($"data: {payload}\n\n", ct);
                    }
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await ctx.Response.WriteAsync(": ping\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
        }
    }
    catch (OperationCanceledException) { }
    finally
    {
        bus.Unsubscribe(subId);
    }
}).RequireAuthorization("Staff");

app.MapPost("/api/tickets/reconcile", async (ReconcileDto d, ClaimsPrincipal user, Db db, ParkingEventBus bus) =>
{
    var id = int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    try
    {
        var res = await db.ReconcileTicket(d.TicketCode, d.Type, d.Reason, id);
        bus.Publish("reconcile", $"Vé {d.TicketCode} vừa được giải phóng");
        return Results.Ok(res);
    }
    catch (ArgumentException e) { return Results.BadRequest(new { message = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
    catch (SqlException e) when (e.Number is 2601 or 2627 or 547 or 1205)
    {
        return Results.Conflict(new { message = "Vé vừa được xử lý hoặc dữ liệu đang bận. Vui lòng kiểm tra lại." });
    }
}).RequireAuthorization("Staff");

app.MapGet("/api/reconciliation/logs", async (Db db) =>
    Results.Ok(await db.ReconciliationLogs())).RequireAuthorization("Staff");

app.MapAdmin();
try
{
    await app.Services.GetRequiredService<Db>().EnsureReconciliationSchema();
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Không thể tự đồng bộ schema hiệu chỉnh khi khởi động.");
}
app.Run();

record LoginDto(string Username, string Password, bool Remember);
record ChangePasswordDto(string? CurrentPassword, string? NewPassword);
record IntakeDto(string Type, string Identity, int? LotId, int? LaneId = null);
record CheckoutDto(string TicketCode, string PaymentMethod, int? LaneId = null);
record ReconcileDto(string TicketCode, string Type, string Reason);
record UserAuth(int Id, string Username, string Hash, string FullName, string Role, bool Active);

sealed partial class Db(string cs)
{
    async Task<SqlConnection> Open()
    {
        var c = new SqlConnection(cs);
        await c.OpenAsync();
        return c;
    }

    static string UnitLabel(string? unit, int step = 1)
    {
        var code = (unit ?? "GIO").Trim().ToUpperInvariant();
        if (code == "MOC_0H") return "ngày (qua 00:00)";
        var baseName = code switch
        {
            "GIAY" => "giây",
            "PHUT" => "phút",
            "NGAY" => "ngày",
            _ => "giờ"
        };
        return step <= 1 ? baseName : $"{step} {baseName}";
    }

    static (int Seconds, int Minutes, int Hours, int Units, string UnitCode, int Step, string UnitText, decimal Amount) CalculateFee(
        DateTime entered, DateTime nowTime, decimal unitRate, string? unit, int step = 1)
    {
        var code = (unit ?? "GIO").Trim().ToUpperInvariant();
        if (code is not ("GIO" or "PHUT" or "GIAY" or "NGAY" or "MOC_0H")) code = "GIO";
        step = Math.Max(1, step);
        var rawSec = Math.Max(0, (nowTime - entered).TotalSeconds);
        var seconds = Math.Max(1, (int)Math.Ceiling(rawSec));
        var minutes = Math.Max(1, (int)Math.Ceiling(rawSec / 60.0));
        var hours = Math.Max(1, (int)Math.Ceiling(Math.Max(1.0, rawSec / 60.0) / 60.0));

        int blocks;
        if (code == "MOC_0H")
        {
            blocks = Math.Max(1, (nowTime.Date - entered.Date).Days + 1);
        }
        else
        {
            double blockSec = code switch
            {
                "GIAY" => step,
                "PHUT" => step * 60.0,
                "NGAY" => step * 86400.0,
                _ => step * 3600.0
            };
            blocks = Math.Max(1, (int)Math.Ceiling(Math.Max(1.0, rawSec) / blockSec));
        }

        return (seconds, minutes, hours, blocks, code, step, UnitLabel(code, step), blocks * unitRate);
    }

    public async Task<UserAuth?> Login(string name)
    {
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT u.MaNguoiDung,u.TenDangNhap,u.MatKhauHash,u.HoTen,r.TenVaiTro,u.DangHoatDong
            FROM dbo.NguoiDung u JOIN dbo.VaiTro r ON r.MaVaiTro=u.MaVaiTro WHERE u.TenDangNhap=@n
            """, c);
        q.Parameters.Add("@n", SqlDbType.NVarChar, 100).Value = name;
        await using var x = await q.ExecuteReaderAsync();
        return await x.ReadAsync()
            ? new(x.GetInt32(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetString(4), x.GetBoolean(5))
            : null;
    }

    public async Task<string> ChangePassword(int userId, string currentPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(currentPassword))
            throw new ArgumentException("Vui lòng nhập mật khẩu hiện tại.");
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length is < 10 or > 128)
            throw new ArgumentException("Mật khẩu mới cần từ 10 đến 128 ký tự.");
        if (newPassword == currentPassword)
            throw new ArgumentException("Mật khẩu mới phải khác mật khẩu hiện tại.");

        await using var c = await Open();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            string? existingHash;
            await using (var q = new SqlCommand(
                "SELECT MatKhauHash FROM dbo.NguoiDung WITH(UPDLOCK,HOLDLOCK) WHERE MaNguoiDung=@id AND DangHoatDong=1", c, tx))
            {
                q.Parameters.Add("@id", SqlDbType.Int).Value = userId;
                existingHash = await q.ExecuteScalarAsync() as string;
            }
            if (existingHash is null)
                throw new InvalidOperationException("Tài khoản không tồn tại hoặc đã bị khóa.");
            if (!PasswordUtil.Verify(currentPassword, existingHash))
                throw new ArgumentException("Mật khẩu hiện tại không đúng.");

            var newHash = PasswordUtil.Hash(newPassword);
            await using (var u = new SqlCommand("UPDATE dbo.NguoiDung SET MatKhauHash=@h WHERE MaNguoiDung=@id", c, tx))
            {
                u.Parameters.Add("@h", SqlDbType.NVarChar, 500).Value = newHash;
                u.Parameters.Add("@id", SqlDbType.Int).Value = userId;
                await u.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return newHash;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<object> Dashboard()
    {
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT COUNT(*) TotalSlots,
                   SUM(CASE WHEN TrangThai='DANG_SU_DUNG' THEN 1 ELSE 0 END) Used,
                   SUM(CASE WHEN TrangThai='TRONG' THEN 1 ELSE 0 END) Free
            FROM dbo.ViTriGiuXe;
            SELECT COUNT(*) FROM dbo.VeGiuXe WHERE TrangThai='DANG_GUI';
            """, c);
        await using var r = await q.ExecuteReaderAsync();
        await r.ReadAsync();
        var total = r.GetInt32(0);
        var used = r.IsDBNull(1) ? 0 : r.GetInt32(1);
        var free = r.IsDBNull(2) ? 0 : r.GetInt32(2);
        await r.NextResultAsync();
        await r.ReadAsync();
        var active = r.GetInt32(0);
        return new { totalSlots = total, occupied = used, free, activeTickets = active, occupancy = total == 0 ? 0 : Math.Round(used * 100.0 / total, 2) };
    }

    public async Task<List<object>> Lots()
    {
        var a = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("SELECT * FROM dbo.vw_SucChuaBaiXe ORDER BY MaBai", c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
            a.Add(new
            {
                lotId = r.GetInt32(0),
                code = r.GetString(1),
                name = r.GetString(2),
                location = r.IsDBNull(3) ? null : r.GetString(3),
                active = r.GetBoolean(4),
                total = r.GetInt32(5),
                used = r.GetInt32(6),
                free = r.GetInt32(7),
                maintenance = r.GetInt32(8)
            });
        return a;
    }

    public async Task<List<object>> Types()
    {
        var a = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("SELECT MaLoai,TenLoai FROM dbo.LoaiPhuongTien ORDER BY MaLoaiPhuongTien", c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync()) a.Add(new { code = r.GetString(0), name = r.GetString(1) });
        return a;
    }

    public async Task<List<object>> Slots(int? lotId, string? type)
    {
        var a = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT v.MaViTri,b.MaBai,b.TenBai,l.MaLoai,l.TenLoai,v.KyHieuViTri,v.TrangThai,v.MaBaiGiuXe
            FROM dbo.ViTriGiuXe v
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe=v.MaBaiGiuXe
            JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien=v.MaLoaiPhuongTien
            WHERE (@lot IS NULL OR v.MaBaiGiuXe=@lot) AND (@type IS NULL OR l.MaLoai=@type)
            ORDER BY b.MaBai,v.KyHieuViTri
            """, c);
        q.Parameters.Add("@lot", SqlDbType.Int).Value = (object?)lotId ?? DBNull.Value;
        q.Parameters.Add("@type", SqlDbType.VarChar, 20).Value = (object?)type ?? DBNull.Value;
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
            a.Add(new
            {
                slotId = r.GetInt32(0),
                lot = r.GetString(1),
                lotName = r.GetString(2),
                type = r.GetString(3),
                typeName = r.GetString(4),
                code = r.GetString(5),
                status = r.GetString(6),
                lotId = r.GetInt32(7)
            });
        return a;
    }

    public async Task<object> Intake(string type, string identity, int employee, int? lotId, int? laneId = null)
    {
        type = (type ?? "").Trim().ToUpperInvariant();
        identity = (identity ?? "").Trim().ToUpperInvariant();
        if (!new[] { "XE_MAY", "O_TO", "XE_DAP" }.Contains(type))
            throw new ArgumentException("Loại phương tiện không hợp lệ.");
        if (string.IsNullOrWhiteSpace(identity))
            throw new ArgumentException("Thiếu biển số hoặc mã xe.");
        if (type == "XE_DAP" && !identity.StartsWith("XD-"))
            throw new ArgumentException("Mã xe đạp phải bắt đầu bằng XD-.");

        await using var c = await Open();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            async Task<object?> Scalar(string sql, Action<SqlCommand>? setup = null)
            {
                await using var q = new SqlCommand(sql, c, tx);
                setup?.Invoke(q);
                return await q.ExecuteScalarAsync();
            }

            int typeId;
            string typeName;
            await using (var q = new SqlCommand("SELECT MaLoaiPhuongTien, TenLoai FROM dbo.LoaiPhuongTien WHERE MaLoai=@t", c, tx))
            {
                q.Parameters.Add("@t", SqlDbType.VarChar, 20).Value = type;
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("Loại phương tiện chưa được cấu hình.");
                typeId = r.GetInt32(0);
                typeName = r.GetString(1);
            }

            var dup = await Scalar(
                "SELECT TOP 1 v.MaSoVe FROM dbo.VeGiuXe v JOIN dbo.PhuongTien p ON p.MaPhuongTien=v.MaPhuongTien WHERE p.BienSo=@b AND v.TrangThai='DANG_GUI'",
                q => q.Parameters.Add("@b", SqlDbType.NVarChar, 60).Value = identity);
            if (dup != null) throw new InvalidOperationException("Phương tiện đã có vé đang gửi: " + dup);

            int priceId;
            decimal hourlyRate;
            string priceUnit;
            int priceStep;
            await using (var q = new SqlCommand("""
                SELECT TOP 1 MaBangGia, DonGiaTheoGio, ISNULL(DonViTinh,'GIO'), ISNULL(ChuKySo,1)
                FROM dbo.BangGia
                WHERE MaLoaiPhuongTien=@t AND DangApDung=1 AND HieuLucTu<=SYSDATETIME()
                  AND (HieuLucDen IS NULL OR HieuLucDen>=SYSDATETIME())
                ORDER BY HieuLucTu DESC
                """, c, tx))
            {
                q.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("Chưa có bảng giá đang áp dụng.");
                priceId = r.GetInt32(0);
                hourlyRate = r.GetDecimal(1);
                priceUnit = r.GetString(2);
                priceStep = r.GetInt32(3);
            }

            int? resolvedLaneId = null;
            string? entryLaneName = null;
            if (laneId.HasValue && laneId.Value > 0)
            {
                await using var ql = new SqlCommand("""
                    SELECT MaLuong, MaBaiGiuXe, TenLuong
                    FROM dbo.LuongKiemSoat
                    WHERE MaLuong=@lid AND Chieu='VAO' AND DangHoatDong=1 AND ISNULL(DaAn,0)=0
                    """, c, tx);
                ql.Parameters.Add("@lid", SqlDbType.Int).Value = laneId.Value;
                await using var rl = await ql.ExecuteReaderAsync();
                if (!await rl.ReadAsync())
                    throw new ArgumentException("Luồng vào không tồn tại hoặc đã bị xóa.");
                resolvedLaneId = rl.GetInt32(0);
                var laneLotId = rl.GetInt32(1);
                entryLaneName = rl.GetString(2);
                if (lotId.HasValue && lotId.Value != laneLotId)
                    throw new ArgumentException("Luồng vào không thuộc bãi xe đã chọn.");
                lotId = laneLotId;
            }

            int slotId;
            int resolvedLotId;
            string slotCode;
            string lotName;
            await using (var q = new SqlCommand("""
                SELECT TOP 1 v.MaViTri, v.KyHieuViTri, b.TenBai, b.MaBaiGiuXe
                FROM dbo.ViTriGiuXe v WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe=v.MaBaiGiuXe
                WHERE v.MaLoaiPhuongTien=@t AND v.TrangThai='TRONG' AND b.DangHoatDong=1
                  AND (@lot IS NULL OR v.MaBaiGiuXe=@lot)
                ORDER BY b.MaBai, v.KyHieuViTri
                """, c, tx))
            {
                q.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                q.Parameters.Add("@lot", SqlDbType.Int).Value = (object?)lotId ?? DBNull.Value;
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("Không còn vị trí trống phù hợp.");
                slotId = r.GetInt32(0);
                slotCode = r.GetString(1);
                lotName = r.GetString(2);
                resolvedLotId = r.GetInt32(3);
            }

            if (!resolvedLaneId.HasValue)
            {
                await using var ql = new SqlCommand("""
                    SELECT TOP 1 MaLuong, TenLuong
                    FROM dbo.LuongKiemSoat
                    WHERE MaBaiGiuXe=@lot AND Chieu='VAO' AND DangHoatDong=1 AND ISNULL(DaAn,0)=0
                    ORDER BY MaLuong
                    """, c, tx);
                ql.Parameters.Add("@lot", SqlDbType.Int).Value = resolvedLotId;
                await using var rl = await ql.ExecuteReaderAsync();
                if (await rl.ReadAsync())
                {
                    resolvedLaneId = rl.GetInt32(0);
                    entryLaneName = rl.GetString(1);
                }
            }

            var vehicle = await Scalar(
                "SELECT MaPhuongTien FROM dbo.PhuongTien WHERE BienSo=@b",
                q => q.Parameters.Add("@b", SqlDbType.NVarChar, 60).Value = identity);

            long vehicleId;
            if (vehicle != null)
            {
                vehicleId = Convert.ToInt64(vehicle);
                var existingType = await Scalar(
                    "SELECT MaLoaiPhuongTien FROM dbo.PhuongTien WHERE MaPhuongTien=@id",
                    q => q.Parameters.Add("@id", SqlDbType.BigInt).Value = vehicleId);
                if (Convert.ToInt32(existingType) != typeId)
                    throw new InvalidOperationException("Mã/biển số này đã đăng ký cho loại phương tiện khác.");
            }
            else
            {
                vehicleId = Convert.ToInt64(await Scalar("""
                    INSERT dbo.PhuongTien(MaLoaiPhuongTien,BienSo,GhiChu)
                    OUTPUT INSERTED.MaPhuongTien VALUES(@t,@b,@note)
                    """, q =>
                {
                    q.Parameters.Add("@t", SqlDbType.Int).Value = typeId;
                    q.Parameters.Add("@b", SqlDbType.NVarChar, 60).Value = identity;
                    q.Parameters.Add("@note", SqlDbType.NVarChar, 400).Value = type == "XE_DAP" ? "Mã định danh xe đạp" : "Biển số từ OCR";
                }));
            }

            var code = "VE-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
            DateTime entryTime;
            await using (var q = new SqlCommand("""
                INSERT dbo.VeGiuXe(MaSoVe,MaPhuongTien,MaViTri,NhanVienNhanXe,MaBangGia,MaLuongVao)
                OUTPUT INSERTED.ThoiGianVao VALUES(@code,@vehicle,@slot,@employee,@price,@laneIn)
                """, c, tx))
            {
                q.Parameters.Add("@code", SqlDbType.VarChar, 40).Value = code;
                q.Parameters.Add("@vehicle", SqlDbType.BigInt).Value = vehicleId;
                q.Parameters.Add("@slot", SqlDbType.Int).Value = slotId;
                q.Parameters.Add("@employee", SqlDbType.Int).Value = employee;
                q.Parameters.Add("@price", SqlDbType.Int).Value = priceId;
                q.Parameters.Add("@laneIn", SqlDbType.Int).Value = (object?)resolvedLaneId ?? DBNull.Value;
                entryTime = Convert.ToDateTime(await q.ExecuteScalarAsync());
            }

            await using (var u = new SqlCommand("UPDATE dbo.ViTriGiuXe SET TrangThai='DANG_SU_DUNG' WHERE MaViTri=@id AND TrangThai='TRONG'", c, tx))
            {
                u.Parameters.Add("@id", SqlDbType.Int).Value = slotId;
                if (await u.ExecuteNonQueryAsync() != 1)
                    throw new InvalidOperationException("Vị trí vừa được sử dụng. Thử lại.");
            }

            await tx.CommitAsync();
            return new
            {
                success = true,
                ticketCode = code,
                vehicle = identity,
                vehicleType = typeName,
                lotId = resolvedLotId,
                lotName,
                slotCode,
                slotId,
                entryLane = entryLaneName,
                entryTime,
                hourlyRate,
                rateUnit = priceUnit,
                rateStep = priceStep,
                unitLabel = UnitLabel(priceUnit, priceStep),
                qrSvg = QrUtil.ToSvg(code),
                message = "Tiếp nhận thành công."
            };
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<List<object>> ActiveTickets()
    {
        var a = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT v.MaSoVe,p.BienSo,l.TenLoai,b.TenBai,s.KyHieuViTri,v.ThoiGianVao
            FROM dbo.VeGiuXe v
            JOIN dbo.PhuongTien p ON p.MaPhuongTien=v.MaPhuongTien
            JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien=p.MaLoaiPhuongTien
            JOIN dbo.ViTriGiuXe s ON s.MaViTri=v.MaViTri
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe=s.MaBaiGiuXe
            WHERE v.TrangThai='DANG_GUI' ORDER BY v.ThoiGianVao DESC
            """, c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
            a.Add(new
            {
                ticket = r.GetString(0),
                identity = r.GetString(1),
                type = r.GetString(2),
                lot = r.GetString(3),
                slot = r.GetString(4),
                entry = r.GetDateTime(5)
            });
        return a;
    }

    public async Task<List<string>> ActivePlateList()
    {
        var list = new List<string>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT p.BienSo
            FROM dbo.VeGiuXe v
            JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
            WHERE v.TrangThai = 'DANG_GUI'
            """, c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(r.GetString(0));
        return list;
    }

    public async Task<object?> CheckoutPreview(string query)
    {
        query = (query ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Vui lòng nhập mã vé hoặc biển số cần tra cứu.");

        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT TOP 1 v.MaSoVe, p.BienSo, l.TenLoai, b.TenBai, s.KyHieuViTri,
                         v.ThoiGianVao, SYSDATETIME() AS NowTime, bg.DonGiaTheoGio, ISNULL(bg.DonViTinh,'GIO'), ISNULL(bg.ChuKySo,1),
                         b.MaBaiGiuXe, lv.TenLuong
            FROM dbo.VeGiuXe v
            JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
            JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien = p.MaLoaiPhuongTien
            JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = s.MaBaiGiuXe
            JOIN dbo.BangGia bg ON bg.MaBangGia = v.MaBangGia
            LEFT JOIN dbo.LuongKiemSoat lv ON lv.MaLuong = v.MaLuongVao
            WHERE v.TrangThai = 'DANG_GUI' AND (v.MaSoVe = @q OR p.BienSo = @q)
            """, c);
        q.Parameters.Add("@q", SqlDbType.NVarChar, 60).Value = query;
        await using var r = await q.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        var ticketCode = r.GetString(0);
        var identity = r.GetString(1);
        var vehicleType = r.GetString(2);
        var lotName = r.GetString(3);
        var slotCode = r.GetString(4);
        var entered = r.GetDateTime(5);
        var nowTime = r.GetDateTime(6);
        var hourly = r.GetDecimal(7);
        var unit = r.GetString(8);
        var step = r.GetInt32(9);
        var lotId = r.GetInt32(10);
        var entryLane = r.IsDBNull(11) ? null : r.GetString(11);
        var fee = CalculateFee(entered, nowTime, hourly, unit, step);

        return new
        {
            ticketCode,
            identity,
            vehicleType,
            lotId,
            lotName,
            slotCode,
            entryLane,
            entryTime = entered,
            previewTime = nowTime,
            hourlyRate = hourly,
            rateUnit = fee.UnitCode,
            unitLabel = fee.UnitText,
            billUnits = fee.Units,
            seconds = fee.Seconds,
            minutes = fee.Minutes,
            hours = fee.Hours,
            amount = fee.Amount
        };
    }

    public async Task<object> Checkout(string ticketQuery, int employee, string method, int? laneId = null)
    {
        ticketQuery = (ticketQuery ?? "").Trim().ToUpperInvariant();
        method = (method ?? "").Trim();
        if (string.IsNullOrWhiteSpace(ticketQuery))
            throw new ArgumentException("Vui lòng nhập mã vé hoặc biển số.");
        if (method is not ("Tiền mặt" or "Chuyển khoản"))
            throw new ArgumentException("Hình thức thanh toán chỉ hỗ trợ Tiền mặt hoặc Chuyển khoản.");

        await using var c = await Open();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            long ticketId;
            int slotId, lotId;
            string ticketCode, identity, vehicleType, lotName, slotCode;
            DateTime entered, nowTime;
            decimal hourly;
            string unit;
            int step;

            await using (var q = new SqlCommand("""
                SELECT TOP 1 v.MaVe, v.MaSoVe, p.BienSo, l.TenLoai, b.TenBai, s.KyHieuViTri,
                             v.MaViTri, v.ThoiGianVao, SYSDATETIME() AS NowTime, bg.DonGiaTheoGio, ISNULL(bg.DonViTinh,'GIO'), ISNULL(bg.ChuKySo,1),
                             b.MaBaiGiuXe
                FROM dbo.VeGiuXe v WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
                JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien = p.MaLoaiPhuongTien
                JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
                JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = s.MaBaiGiuXe
                JOIN dbo.BangGia bg ON bg.MaBangGia = v.MaBangGia
                WHERE v.TrangThai = 'DANG_GUI' AND (v.MaSoVe = @q OR p.BienSo = @q)
                """, c, tx))
            {
                q.Parameters.Add("@q", SqlDbType.NVarChar, 60).Value = ticketQuery;
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync()) throw new InvalidOperationException("Không tìm thấy vé đang gửi.");
                ticketId = r.GetInt64(0);
                ticketCode = r.GetString(1);
                identity = r.GetString(2);
                vehicleType = r.GetString(3);
                lotName = r.GetString(4);
                slotCode = r.GetString(5);
                slotId = r.GetInt32(6);
                entered = r.GetDateTime(7);
                nowTime = r.GetDateTime(8);
                hourly = r.GetDecimal(9);
                unit = r.GetString(10);
                step = r.GetInt32(11);
                lotId = r.GetInt32(12);
            }

            int? exitLaneId = null;
            string? exitLaneName = null;
            if (laneId.HasValue && laneId.Value > 0)
            {
                await using var ql = new SqlCommand("""
                    SELECT MaLuong, TenLuong
                    FROM dbo.LuongKiemSoat
                    WHERE MaLuong=@lid AND MaBaiGiuXe=@lot AND Chieu='RA' AND DangHoatDong=1 AND ISNULL(DaAn,0)=0
                    """, c, tx);
                ql.Parameters.Add("@lid", SqlDbType.Int).Value = laneId.Value;
                ql.Parameters.Add("@lot", SqlDbType.Int).Value = lotId;
                await using var rl = await ql.ExecuteReaderAsync();
                if (!await rl.ReadAsync())
                    throw new ArgumentException("Luồng ra không hợp lệ hoặc không thuộc bãi xe của vé này.");
                exitLaneId = rl.GetInt32(0);
                exitLaneName = rl.GetString(1);
            }
            else
            {
                await using var ql = new SqlCommand("""
                    SELECT TOP 1 MaLuong, TenLuong
                    FROM dbo.LuongKiemSoat
                    WHERE MaBaiGiuXe=@lot AND Chieu='RA' AND DangHoatDong=1 AND ISNULL(DaAn,0)=0
                    ORDER BY MaLuong
                    """, c, tx);
                ql.Parameters.Add("@lot", SqlDbType.Int).Value = lotId;
                await using var rl = await ql.ExecuteReaderAsync();
                if (await rl.ReadAsync())
                {
                    exitLaneId = rl.GetInt32(0);
                    exitLaneName = rl.GetString(1);
                }
            }

            var fee = CalculateFee(entered, nowTime, hourly, unit, step);

            await using (var q = new SqlCommand(
                "UPDATE dbo.VeGiuXe SET TrangThai='DA_TRA', ThoiGianRa=@now, NhanVienTraXe=@u, MaLuongRa=@laneOut WHERE MaVe=@id", c, tx))
            {
                q.Parameters.Add("@now", SqlDbType.DateTime2).Value = nowTime;
                q.Parameters.Add("@u", SqlDbType.Int).Value = employee;
                q.Parameters.Add("@laneOut", SqlDbType.Int).Value = (object?)exitLaneId ?? DBNull.Value;
                q.Parameters.Add("@id", SqlDbType.BigInt).Value = ticketId;
                await q.ExecuteNonQueryAsync();
            }

            await using (var q = new SqlCommand("UPDATE dbo.ViTriGiuXe SET TrangThai='TRONG' WHERE MaViTri=@id", c, tx))
            {
                q.Parameters.Add("@id", SqlDbType.Int).Value = slotId;
                await q.ExecuteNonQueryAsync();
            }

            await using (var q = new SqlCommand(
                "INSERT dbo.ThanhToan(MaVe,SoTien,ThoiGianThanhToan,HinhThucThanhToan,NhanVienThu) VALUES(@v,@a,@now,@m,@u)", c, tx))
            {
                q.Parameters.Add("@v", SqlDbType.BigInt).Value = ticketId;
                var pAmt = q.Parameters.Add("@a", SqlDbType.Decimal);
                pAmt.Precision = 12;
                pAmt.Scale = 2;
                pAmt.Value = fee.Amount;
                q.Parameters.Add("@now", SqlDbType.DateTime2).Value = nowTime;
                q.Parameters.Add("@m", SqlDbType.NVarChar, 50).Value = method;
                q.Parameters.Add("@u", SqlDbType.Int).Value = employee;
                await q.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return new
            {
                success = true,
                ticket = ticketCode,
                identity,
                vehicleType,
                lotName,
                slotCode,
                exitLane = exitLaneName,
                entryTime = entered,
                exitTime = nowTime,
                hourlyRate = hourly,
                rateUnit = fee.UnitCode,
                unitLabel = fee.UnitText,
                billUnits = fee.Units,
                seconds = fee.Seconds,
                paymentMethod = method,
                amount = fee.Amount,
                hours = fee.Hours,
                minutes = fee.Minutes,
                message = "Trả xe và thanh toán thành công."
            };
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<object> DailyReport()
    {
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT COUNT(*) AS PaidCount, COALESCE(SUM(SoTien),0) AS Revenue
            FROM dbo.ThanhToan
            WHERE CAST(ThoiGianThanhToan AS date)=CAST(SYSDATETIME() AS date);
            SELECT l.TenLoai, COUNT(*)
            FROM dbo.VeGiuXe v
            JOIN dbo.PhuongTien p ON p.MaPhuongTien=v.MaPhuongTien
            JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien=p.MaLoaiPhuongTien
            WHERE CAST(v.ThoiGianVao AS date)=CAST(SYSDATETIME() AS date)
            GROUP BY l.TenLoai;
            """, c);
        await using var r = await q.ExecuteReaderAsync();
        await r.ReadAsync();
        var count = r.GetInt32(0);
        var revenue = r.GetDecimal(1);
        var types = new List<object>();
        await r.NextResultAsync();
        while (await r.ReadAsync()) types.Add(new { type = r.GetString(0), count = r.GetInt32(1) });
        return new { paidCount = count, revenue, vehicleCounts = types };
    }

    public async Task<List<object>> Users()
    {
        var a = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand(
            "SELECT u.MaNguoiDung,u.TenDangNhap,u.HoTen,r.TenVaiTro,u.DangHoatDong FROM dbo.NguoiDung u JOIN dbo.VaiTro r ON r.MaVaiTro=u.MaVaiTro ORDER BY u.MaNguoiDung", c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
            a.Add(new
            {
                id = r.GetInt32(0),
                username = r.GetString(1),
                fullName = r.GetString(2),
                role = r.GetString(3),
                active = r.GetBoolean(4)
            });
        return a;
    }

    public async Task EnsureReconciliationSchema()
    {
        await using var c = await Open();
        var batches = new[]
        {
            """
            IF COL_LENGTH(N'dbo.BangGia', N'DonViTinh') IS NULL
                ALTER TABLE dbo.BangGia ADD DonViTinh VARCHAR(10) NOT NULL CONSTRAINT DF_BangGia_DonViTinh DEFAULT 'GIO';
            """,
            """
            IF EXISTS (
                SELECT 1 FROM sys.check_constraints
                WHERE name = N'CK_BangGia_DonViTinh'
                  AND parent_object_id = OBJECT_ID(N'dbo.BangGia')
                  AND definition NOT LIKE N'%MOC_0H%'
            )
                ALTER TABLE dbo.BangGia DROP CONSTRAINT CK_BangGia_DonViTinh;
            """,
            """
            IF NOT EXISTS (
                SELECT 1 FROM sys.check_constraints
                WHERE name = N'CK_BangGia_DonViTinh'
                  AND parent_object_id = OBJECT_ID(N'dbo.BangGia')
            )
                ALTER TABLE dbo.BangGia ADD CONSTRAINT CK_BangGia_DonViTinh CHECK(DonViTinh IN ('GIO','PHUT','GIAY','NGAY','MOC_0H'));
            """,
            """
            IF COL_LENGTH(N'dbo.BangGia', N'ChuKySo') IS NULL
                ALTER TABLE dbo.BangGia ADD ChuKySo INT NOT NULL CONSTRAINT DF_BangGia_ChuKySo DEFAULT 1;
            """,
            """
            IF COL_LENGTH(N'dbo.BangGia', N'DaAn') IS NULL
                ALTER TABLE dbo.BangGia ADD DaAn BIT NOT NULL CONSTRAINT DF_BangGia_DaAn DEFAULT 0;
            """,
            """
            IF COL_LENGTH(N'dbo.VeGiuXe', N'GhiChuHieuChinh') IS NULL
                ALTER TABLE dbo.VeGiuXe ADD GhiChuHieuChinh NVARCHAR(300) NULL;
            """,
            """
            IF EXISTS (
                SELECT 1 FROM sys.check_constraints
                WHERE name = N'CK_Ve_TrangThai'
                  AND parent_object_id = OBJECT_ID(N'dbo.VeGiuXe')
                  AND definition NOT LIKE N'%HIEU_CHINH_DONG%'
            )
            BEGIN
                ALTER TABLE dbo.VeGiuXe DROP CONSTRAINT CK_Ve_TrangThai;
                ALTER TABLE dbo.VeGiuXe ADD CONSTRAINT CK_Ve_TrangThai CHECK(TrangThai IN ('DANG_GUI', 'DA_TRA', 'HIEU_CHINH_DONG'));
            END
            """,
            """
            IF OBJECT_ID(N'dbo.HieuChinhSaiLech', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.HieuChinhSaiLech(
                    MaHieuChinh BIGINT IDENTITY(1,1) PRIMARY KEY,
                    MaBaiGiuXe INT NOT NULL,
                    MaViTri INT NULL,
                    MaVe BIGINT NULL,
                    LoaiHieuChinh VARCHAR(30) NOT NULL,
                    SoChoTrongTruoc INT NOT NULL,
                    SoChoTrongSau INT NOT NULL,
                    ChenhLech AS (SoChoTrongSau - SoChoTrongTruoc) PERSISTED,
                    LyDo NVARCHAR(400) NOT NULL,
                    NguoiThucHien INT NOT NULL,
                    ThoiGianHieuChinh DATETIME2 NOT NULL CONSTRAINT DF_HieuChinh_ThoiGian DEFAULT SYSDATETIME(),
                    CONSTRAINT FK_HieuChinh_Bai FOREIGN KEY(MaBaiGiuXe) REFERENCES dbo.BaiGiuXe(MaBaiGiuXe),
                    CONSTRAINT FK_HieuChinh_ViTri FOREIGN KEY(MaViTri) REFERENCES dbo.ViTriGiuXe(MaViTri),
                    CONSTRAINT FK_HieuChinh_Ve FOREIGN KEY(MaVe) REFERENCES dbo.VeGiuXe(MaVe),
                    CONSTRAINT FK_HieuChinh_NguoiDung FOREIGN KEY(NguoiThucHien) REFERENCES dbo.NguoiDung(MaNguoiDung),
                    CONSTRAINT CK_HieuChinh_Loai CHECK(LoaiHieuChinh IN ('XE_RA_KHONG_QUET', 'DONG_BO_VI_TRI', 'DIEU_CHINH_THU_CONG'))
                );
            END
            """,
            """
            IF OBJECT_ID(N'dbo.LuongKiemSoat', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.LuongKiemSoat(
                    MaLuong INT IDENTITY(1,1) PRIMARY KEY,
                    MaBaiGiuXe INT NOT NULL,
                    TenLuong NVARCHAR(80) NOT NULL,
                    Chieu VARCHAR(10) NOT NULL,
                    DangHoatDong BIT NOT NULL CONSTRAINT DF_Luong_HoatDong DEFAULT 1,
                    DaAn BIT NOT NULL CONSTRAINT DF_Luong_DaAn DEFAULT 0,
                    CONSTRAINT FK_Luong_Bai FOREIGN KEY(MaBaiGiuXe) REFERENCES dbo.BaiGiuXe(MaBaiGiuXe),
                    CONSTRAINT CK_Luong_Chieu CHECK(Chieu IN ('VAO', 'RA'))
                );
            END
            """,
            """
            IF COL_LENGTH(N'dbo.VeGiuXe', N'MaLuongVao') IS NULL
                ALTER TABLE dbo.VeGiuXe ADD MaLuongVao INT NULL CONSTRAINT FK_Ve_LuongVao FOREIGN KEY REFERENCES dbo.LuongKiemSoat(MaLuong);
            """,
            """
            IF COL_LENGTH(N'dbo.VeGiuXe', N'MaLuongRa') IS NULL
                ALTER TABLE dbo.VeGiuXe ADD MaLuongRa INT NULL CONSTRAINT FK_Ve_LuongRa FOREIGN KEY REFERENCES dbo.LuongKiemSoat(MaLuong);
            """,
            """
            INSERT dbo.LuongKiemSoat(MaBaiGiuXe, TenLuong, Chieu)
            SELECT b.MaBaiGiuXe, v.TenLuong, v.Chieu
            FROM dbo.BaiGiuXe b
            CROSS JOIN (VALUES
                (N'Luồng vào 1', 'VAO'),
                (N'Luồng vào 2', 'VAO'),
                (N'Luồng ra 1', 'RA'),
                (N'Luồng ra 2', 'RA')
            ) AS v(TenLuong, Chieu)
            WHERE NOT EXISTS (SELECT 1 FROM dbo.LuongKiemSoat l WHERE l.MaBaiGiuXe = b.MaBaiGiuXe);
            """
        };
        foreach (var batch in batches)
        {
            await using var cmd = new SqlCommand(batch, c);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task<List<object>> TicketHistory(string? status, string? search, string? dateFilter)
    {
        status = (status ?? "").Trim().ToUpperInvariant();
        if (status is not ("DANG_GUI" or "DA_TRA" or "HIEU_CHINH_DONG")) status = "";
        search = (search ?? "").Trim();
        DateTime? day = DateTime.TryParse(dateFilter, out var parsed) ? parsed.Date : null;

        var rows = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT TOP 200
                v.MaSoVe, p.BienSo, l.TenLoai, b.TenBai, s.KyHieuViTri,
                v.ThoiGianVao, v.ThoiGianRa, v.TrangThai, v.GhiChuHieuChinh,
                tt.SoTien, tt.HinhThucThanhToan,
                lv.TenLuong, lr.TenLuong
            FROM dbo.VeGiuXe v
            JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
            JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien = p.MaLoaiPhuongTien
            JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = s.MaBaiGiuXe
            LEFT JOIN dbo.ThanhToan tt ON tt.MaVe = v.MaVe
            LEFT JOIN dbo.LuongKiemSoat lv ON lv.MaLuong = v.MaLuongVao
            LEFT JOIN dbo.LuongKiemSoat lr ON lr.MaLuong = v.MaLuongRa
            WHERE (@st = '' OR v.TrangThai = @st)
              AND (@day IS NULL OR CAST(v.ThoiGianVao AS date) = @day OR CAST(v.ThoiGianRa AS date) = @day)
              AND (@kw = '' OR v.MaSoVe LIKE @kw OR p.BienSo LIKE @kw OR s.KyHieuViTri LIKE @kw OR ISNULL(v.GhiChuHieuChinh, N'') LIKE @kw)
            ORDER BY v.ThoiGianVao DESC, v.MaVe DESC
            """, c);
        q.Parameters.Add("@st", SqlDbType.VarChar, 30).Value = status;
        q.Parameters.Add("@day", SqlDbType.Date).Value = (object?)day ?? DBNull.Value;
        q.Parameters.Add("@kw", SqlDbType.NVarChar, 120).Value = string.IsNullOrEmpty(search) ? "" : $"%{search}%";

        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            rows.Add(new
            {
                ticket = r.GetString(0),
                identity = r.GetString(1),
                type = r.GetString(2),
                lot = r.GetString(3),
                slot = r.GetString(4),
                entryTime = r.GetDateTime(5),
                exitTime = r.IsDBNull(6) ? (DateTime?)null : r.GetDateTime(6),
                status = r.GetString(7),
                note = r.IsDBNull(8) ? null : r.GetString(8),
                amount = r.IsDBNull(9) ? (decimal?)null : r.GetDecimal(9),
                paymentMethod = r.IsDBNull(10) ? null : r.GetString(10),
                entryLane = r.IsDBNull(11) ? null : r.GetString(11),
                exitLane = r.IsDBNull(12) ? null : r.GetString(12)
            });
        }
        return rows;
    }

    public async Task<object> ReconcileTicket(string ticketCode, string reconcileType, string reason, int employeeId)
    {
        ticketCode = (ticketCode ?? "").Trim().ToUpperInvariant();
        reconcileType = (reconcileType ?? "").Trim().ToUpperInvariant();
        reason = (reason ?? "").Trim();

        if (string.IsNullOrWhiteSpace(ticketCode))
            throw new ArgumentException("Thiếu mã vé cần hiệu chỉnh.");
        if (reconcileType is not ("XE_RA_KHONG_QUET" or "DIEU_CHINH_THU_CONG" or "DONG_BO_VI_TRI"))
            throw new ArgumentException("Loại hiệu chỉnh không hợp lệ.");
        if (reason.Length > 300)
            throw new ArgumentException("Ghi chú tối đa 300 ký tự.");

        await EnsureReconciliationSchema();

        await using var c = await Open();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            long ticketId;
            int slotId, lotId;
            string plate, slotCode, lotName;

            await using (var q = new SqlCommand("""
                SELECT TOP 1 v.MaVe, v.MaViTri, s.MaBaiGiuXe, p.BienSo, s.KyHieuViTri, b.TenBai
                FROM dbo.VeGiuXe v WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
                JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
                JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = s.MaBaiGiuXe
                WHERE v.MaSoVe = @code AND v.TrangThai = 'DANG_GUI'
                """, c, tx))
            {
                q.Parameters.Add("@code", SqlDbType.VarChar, 40).Value = ticketCode;
                await using var r = await q.ExecuteReaderAsync();
                if (!await r.ReadAsync())
                    throw new InvalidOperationException("Không tìm thấy vé đang gửi này (có thể vé đã được trả hoặc đã hiệu chỉnh).");
                ticketId = r.GetInt64(0);
                slotId = r.GetInt32(1);
                lotId = r.GetInt32(2);
                plate = r.GetString(3);
                slotCode = r.GetString(4);
                lotName = r.GetString(5);
            }

            int freeBefore;
            await using (var q = new SqlCommand("SELECT COUNT(*) FROM dbo.ViTriGiuXe WHERE MaBaiGiuXe=@lot AND TrangThai='TRONG'", c, tx))
            {
                q.Parameters.Add("@lot", SqlDbType.Int).Value = lotId;
                freeBefore = Convert.ToInt32(await q.ExecuteScalarAsync());
            }

            var typeLabel = reconcileType switch
            {
                "XE_RA_KHONG_QUET" => "Xe ra quên quẹt",
                "DIEU_CHINH_THU_CONG" => "Xe bỏ lại / xử lý tồn",
                _ => "Đồng bộ sai lệch vị trí"
            };
            if (string.IsNullOrWhiteSpace(reason)) reason = typeLabel;
            var fullNote = reason == typeLabel ? typeLabel : $"[{typeLabel}] {reason}";
            if (fullNote.Length > 300) fullNote = fullNote[..300];

            await using (var u = new SqlCommand("""
                UPDATE dbo.VeGiuXe
                SET TrangThai = 'HIEU_CHINH_DONG',
                    ThoiGianRa = SYSDATETIME(),
                    NhanVienTraXe = @emp,
                    GhiChuHieuChinh = @note
                WHERE MaVe = @id
                """, c, tx))
            {
                u.Parameters.Add("@emp", SqlDbType.Int).Value = employeeId;
                u.Parameters.Add("@note", SqlDbType.NVarChar, 300).Value = fullNote;
                u.Parameters.Add("@id", SqlDbType.BigInt).Value = ticketId;
                await u.ExecuteNonQueryAsync();
            }

            await using (var u = new SqlCommand("UPDATE dbo.ViTriGiuXe SET TrangThai = 'TRONG' WHERE MaViTri = @slot", c, tx))
            {
                u.Parameters.Add("@slot", SqlDbType.Int).Value = slotId;
                await u.ExecuteNonQueryAsync();
            }

            int freeAfter;
            await using (var q = new SqlCommand("SELECT COUNT(*) FROM dbo.ViTriGiuXe WHERE MaBaiGiuXe=@lot AND TrangThai='TRONG'", c, tx))
            {
                q.Parameters.Add("@lot", SqlDbType.Int).Value = lotId;
                freeAfter = Convert.ToInt32(await q.ExecuteScalarAsync());
            }

            await using (var ins = new SqlCommand("""
                INSERT dbo.HieuChinhSaiLech(MaBaiGiuXe, MaViTri, MaVe, LoaiHieuChinh, SoChoTrongTruoc, SoChoTrongSau, LyDo, NguoiThucHien)
                VALUES(@lot, @slot, @ve, @type, @before, @after, @reason, @emp)
                """, c, tx))
            {
                ins.Parameters.Add("@lot", SqlDbType.Int).Value = lotId;
                ins.Parameters.Add("@slot", SqlDbType.Int).Value = slotId;
                ins.Parameters.Add("@ve", SqlDbType.BigInt).Value = ticketId;
                ins.Parameters.Add("@type", SqlDbType.VarChar, 30).Value = reconcileType;
                ins.Parameters.Add("@before", SqlDbType.Int).Value = freeBefore;
                ins.Parameters.Add("@after", SqlDbType.Int).Value = freeAfter;
                ins.Parameters.Add("@reason", SqlDbType.NVarChar, 400).Value = reason;
                ins.Parameters.Add("@emp", SqlDbType.Int).Value = employeeId;
                await ins.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return new
            {
                success = true,
                ticket = ticketCode,
                identity = plate,
                lotName,
                slotCode,
                freeBefore,
                freeAfter,
                message = $"Đã hiệu chỉnh đóng vé {ticketCode} và giải phóng vị trí {slotCode}."
            };
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<List<object>> ReconciliationLogs()
    {
        var rows = new List<object>();
        await using var c = await Open();
        await using var q = new SqlCommand("""
            SELECT TOP 50
                h.ThoiGianHieuChinh, b.TenBai, s.KyHieuViTri, v.MaSoVe, p.BienSo,
                h.LoaiHieuChinh, h.SoChoTrongTruoc, h.SoChoTrongSau, h.LyDo, u.HoTen
            FROM dbo.HieuChinhSaiLech h
            JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = h.MaBaiGiuXe
            LEFT JOIN dbo.ViTriGiuXe s ON s.MaViTri = h.MaViTri
            LEFT JOIN dbo.VeGiuXe v ON v.MaVe = h.MaVe
            LEFT JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
            JOIN dbo.NguoiDung u ON u.MaNguoiDung = h.NguoiThucHien
            ORDER BY h.ThoiGianHieuChinh DESC, h.MaHieuChinh DESC
            """, c);
        await using var r = await q.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            rows.Add(new
            {
                time = r.GetDateTime(0),
                lot = r.GetString(1),
                slot = r.IsDBNull(2) ? "-" : r.GetString(2),
                ticket = r.IsDBNull(3) ? "-" : r.GetString(3),
                identity = r.IsDBNull(4) ? "-" : r.GetString(4),
                type = r.GetString(5),
                freeBefore = r.GetInt32(6),
                freeAfter = r.GetInt32(7),
                reason = r.GetString(8),
                actor = r.GetString(9)
            });
        }
        return rows;
    }
}

static class PasswordUtil
{
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
        return $"PBKDF2-SHA256$600000${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string password, string stored)
    {
        try
        {
            var p = stored.Split('$');
            if (p.Length != 4 || p[0] != "PBKDF2-SHA256") return false;
            var salt = Convert.FromBase64String(p[2]);
            var expected = Convert.FromBase64String(p[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(p[1]), HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}

static class QrUtil
{
    public static string ToSvg(string content)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(4);
    }
}

sealed class AlprClient(HttpClient http)
{
    static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            using var resp = await http.GetAsync("/health", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<AlprRecognizeDto> RecognizeAsync(
        Stream fileStream,
        string fileName,
        string? contentType,
        IEnumerable<string> activePlates,
        CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType);
        form.Add(streamContent, "file", string.IsNullOrWhiteSpace(fileName) ? "plate.jpg" : fileName);
        form.Add(new StringContent("CONG01"), "gate_code");
        form.Add(new StringContent("1"), "direction");
        form.Add(new StringContent("true"), "enable_preprocess");
        form.Add(new StringContent("true"), "enable_fsm");
        form.Add(new StringContent(JsonSerializer.Serialize(activePlates)), "active_plates_json");

        using var resp = await http.PostAsync("/api/v1/recognize", form, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"ALPR Service trả về lỗi HTTP {(int)resp.StatusCode}: {json}");

        return JsonSerializer.Deserialize<AlprRecognizeDto>(json, JsonOpts)
            ?? throw new InvalidOperationException("Không đọc được phản hồi JSON từ dịch vụ ALPR.");
    }
}

sealed class AlprCandidateDto
{
    [JsonPropertyName("plate")] public string Plate { get; set; } = "";
    [JsonPropertyName("distance")] public int Distance { get; set; }
}

sealed class AlprRecognizeDto
{
    [JsonPropertyName("detected")] public bool Detected { get; set; }
    [JsonPropertyName("raw_ocr")] public string RawOcr { get; set; } = "";
    [JsonPropertyName("post_processed_plate")] public string PostProcessedPlate { get; set; } = "";
    [JsonPropertyName("final_plate")] public string FinalPlate { get; set; } = "";
    [JsonPropertyName("confidence")] public double Confidence { get; set; }
    [JsonPropertyName("latency_ms")] public int LatencyMs { get; set; }
    [JsonPropertyName("vehicle_type_code")] public string VehicleTypeCode { get; set; } = "LP01";
    [JsonPropertyName("dual_candidates")] public List<string> DualCandidates { get; set; } = new();
    [JsonPropertyName("top_candidates")] public List<AlprCandidateDto> TopCandidates { get; set; } = new();
    [JsonPropertyName("crop_image_base64")] public string? CropImageBase64 { get; set; }
    [JsonPropertyName("annotated_image_base64")] public string? AnnotatedImageBase64 { get; set; }
}

sealed class ParkingEventBus
{
    private readonly ConcurrentDictionary<Guid, Channel<string>> _subs = new();

    public (Guid Id, ChannelReader<string> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _subs[id] = ch;
        return (id, ch.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_subs.TryRemove(id, out var ch))
            ch.Writer.TryComplete();
    }

    public void Publish(string kind, string message)
    {
        var payload = JsonSerializer.Serialize(new { kind, message, at = DateTime.Now.ToString("HH:mm:ss") });
        foreach (var ch in _subs.Values)
            ch.Writer.TryWrite(payload);
    }
}
