/*
 =============================================================================
 NTU SMART PARKING - MIGRATION 02
 Bo sung: Nhieu cong kiem soat, Nhat ky su kien quet the/cam bien (chong quet trung),
          Hieu chinh sai lech thu cong (xe ra khong quet), va View thoi gian thuc.
 An toan: KHONG xoa database, KHONG xoa bang cu, KHONG mat du lieu da co.
          Co the chay lai nhieu lan (idempotent).
 =============================================================================
*/

USE master;
GO
IF DB_ID(N'NTU_SmartParking') IS NULL
    THROW 51001, N'Chua ton tai database NTU_SmartParking. Hay chay 01_Setup_Full.sql truoc.', 1;
GO

USE NTU_SmartParking;
GO

/* ---------------------------------------------------------------------------
   1. BANG CONG KIEM SOAT (Nhieu cong vao / ra dong thoi cho tung bai)
   --------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.CongKiemSoat', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CongKiemSoat(
        MaCong INT IDENTITY(1,1) PRIMARY KEY,
        MaKyHieuCong VARCHAR(30) NOT NULL UNIQUE,
        TenCong NVARCHAR(120) NOT NULL,
        MaBaiGiuXe INT NOT NULL,
        Chieu VARCHAR(15) NOT NULL,
        LoaiThietBi VARCHAR(20) NOT NULL CONSTRAINT DF_Cong_ThietBi DEFAULT 'THE_TU',
        DangHoatDong BIT NOT NULL CONSTRAINT DF_Cong_HoatDong DEFAULT 1,
        NgayTao DATETIME2 NOT NULL CONSTRAINT DF_Cong_NgayTao DEFAULT SYSDATETIME(),
        CONSTRAINT FK_Cong_BaiGiuXe FOREIGN KEY(MaBaiGiuXe) REFERENCES dbo.BaiGiuXe(MaBaiGiuXe),
        CONSTRAINT CK_Cong_Chieu CHECK(Chieu IN ('VAO', 'RA', 'HAI_CHIEU')),
        CONSTRAINT CK_Cong_ThietBi CHECK(LoaiThietBi IN ('THE_TU', 'CAM_BIEN', 'CAMERA_OCR'))
    );
END
GO

/* ---------------------------------------------------------------------------
   2. MO RONG BANG VeGiuXe (Giu nguyen du lieu cu, chi them cot tuy chon
      va trang thai HIEU_CHINH_DONG cho truong hop xe ra khong quet)
   --------------------------------------------------------------------------- */
IF COL_LENGTH(N'dbo.VeGiuXe', N'MaCongVao') IS NULL
BEGIN
    ALTER TABLE dbo.VeGiuXe ADD MaCongVao INT NULL;
    ALTER TABLE dbo.VeGiuXe ADD CONSTRAINT FK_Ve_CongVao FOREIGN KEY(MaCongVao) REFERENCES dbo.CongKiemSoat(MaCong);
END
GO

IF COL_LENGTH(N'dbo.VeGiuXe', N'MaCongRa') IS NULL
BEGIN
    ALTER TABLE dbo.VeGiuXe ADD MaCongRa INT NULL;
    ALTER TABLE dbo.VeGiuXe ADD CONSTRAINT FK_Ve_CongRa FOREIGN KEY(MaCongRa) REFERENCES dbo.CongKiemSoat(MaCong);
END
GO

IF COL_LENGTH(N'dbo.VeGiuXe', N'GhiChuHieuChinh') IS NULL
BEGIN
    ALTER TABLE dbo.VeGiuXe ADD GhiChuHieuChinh NVARCHAR(300) NULL;
END
GO

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_Ve_TrangThai' AND parent_object_id = OBJECT_ID(N'dbo.VeGiuXe')
)
BEGIN
    ALTER TABLE dbo.VeGiuXe DROP CONSTRAINT CK_Ve_TrangThai;
END
GO

ALTER TABLE dbo.VeGiuXe
ADD CONSTRAINT CK_Ve_TrangThai CHECK(TrangThai IN ('DANG_GUI', 'DA_TRA', 'HIEU_CHINH_DONG'));
GO

/* ---------------------------------------------------------------------------
   3. BANG NHAT KY SU KIEN QUET THE / CAM BIEN (Luu lich su vao-ra & chong quet trung)
   --------------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.NhatKySuKien', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NhatKySuKien(
        MaSuKien BIGINT IDENTITY(1,1) PRIMARY KEY,
        EventKey VARCHAR(100) NULL,
        MaCong INT NULL,
        MaBaiGiuXe INT NULL,
        Huong VARCHAR(10) NOT NULL,
        NguonSuKien VARCHAR(20) NOT NULL CONSTRAINT DF_SuKien_Nguon DEFAULT 'THE_TU',
        MaDinhDanh NVARCHAR(60) NOT NULL,
        MaLoaiPhuongTien INT NULL,
        MaVe BIGINT NULL,
        KetQua VARCHAR(25) NOT NULL,
        ThongDiep NVARCHAR(300) NULL,
        ThoiGianSuKien DATETIME2 NOT NULL CONSTRAINT DF_SuKien_ThoiGian DEFAULT SYSDATETIME(),
        NhanVienThucHien INT NULL,
        CONSTRAINT FK_SuKien_Cong FOREIGN KEY(MaCong) REFERENCES dbo.CongKiemSoat(MaCong),
        CONSTRAINT FK_SuKien_Bai FOREIGN KEY(MaBaiGiuXe) REFERENCES dbo.BaiGiuXe(MaBaiGiuXe),
        CONSTRAINT FK_SuKien_Loai FOREIGN KEY(MaLoaiPhuongTien) REFERENCES dbo.LoaiPhuongTien(MaLoaiPhuongTien),
        CONSTRAINT FK_SuKien_Ve FOREIGN KEY(MaVe) REFERENCES dbo.VeGiuXe(MaVe),
        CONSTRAINT FK_SuKien_NhanVien FOREIGN KEY(NhanVienThucHien) REFERENCES dbo.NguoiDung(MaNguoiDung),
        CONSTRAINT CK_SuKien_Huong CHECK(Huong IN ('VAO', 'RA')),
        CONSTRAINT CK_SuKien_Nguon CHECK(NguonSuKien IN ('THE_TU', 'CAM_BIEN', 'THU_CONG', 'OCR')),
        CONSTRAINT CK_SuKien_KetQua CHECK(KetQua IN ('HOP_LE', 'QUET_TRUNG', 'HET_CHO', 'KHONG_TIM_THAY', 'LOI'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_NhatKySuKien_EventKey' AND object_id = OBJECT_ID(N'dbo.NhatKySuKien'))
    CREATE UNIQUE INDEX UX_NhatKySuKien_EventKey ON dbo.NhatKySuKien(EventKey) WHERE EventKey IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_NhatKySuKien_ThoiGian' AND object_id = OBJECT_ID(N'dbo.NhatKySuKien'))
    CREATE INDEX IX_NhatKySuKien_ThoiGian ON dbo.NhatKySuKien(ThoiGianSuKien DESC);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_NhatKySuKien_DinhDanh_Huong' AND object_id = OBJECT_ID(N'dbo.NhatKySuKien'))
    CREATE INDEX IX_NhatKySuKien_DinhDanh_Huong ON dbo.NhatKySuKien(MaDinhDanh, Huong, ThoiGianSuKien DESC);
GO

/* ---------------------------------------------------------------------------
   4. BANG HIEU CHINH SAI LECH THU CONG (Xe ra khong quet / Dong bo so cho)
   --------------------------------------------------------------------------- */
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
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HieuChinh_ThoiGian' AND object_id = OBJECT_ID(N'dbo.HieuChinhSaiLech'))
    CREATE INDEX IX_HieuChinh_ThoiGian ON dbo.HieuChinhSaiLech(ThoiGianHieuChinh DESC);
GO

/* ---------------------------------------------------------------------------
   5. DU LIEU MAU CAC CONG KIEM SOAT (Moi bai co 2 cong vao + 1 cong ra de test dong thoi)
   --------------------------------------------------------------------------- */
DECLARE @BaiA INT = (SELECT MaBaiGiuXe FROM dbo.BaiGiuXe WHERE MaBai = 'BAI_A');
DECLARE @BaiB INT = (SELECT MaBaiGiuXe FROM dbo.BaiGiuXe WHERE MaBai = 'BAI_B');

IF @BaiA IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'A-VAO-1')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('A-VAO-1', N'Cổng vào 1 - Bãi A', @BaiA, 'VAO', 'THE_TU');

    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'A-VAO-2')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('A-VAO-2', N'Cổng vào 2 - Bãi A', @BaiA, 'VAO', 'CAM_BIEN');

    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'A-RA-1')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('A-RA-1', N'Cổng ra 1 - Bãi A', @BaiA, 'RA', 'THE_TU');
END

IF @BaiB IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'B-VAO-1')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('B-VAO-1', N'Cổng vào 1 - Bãi B', @BaiB, 'VAO', 'THE_TU');

    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'B-VAO-2')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('B-VAO-2', N'Cổng vào 2 - Bãi B', @BaiB, 'VAO', 'CAM_BIEN');

    IF NOT EXISTS (SELECT 1 FROM dbo.CongKiemSoat WHERE MaKyHieuCong = 'B-RA-1')
        INSERT dbo.CongKiemSoat(MaKyHieuCong, TenCong, MaBaiGiuXe, Chieu, LoaiThietBi)
        VALUES ('B-RA-1', N'Cổng ra 1 - Bãi B', @BaiB, 'RA', 'THE_TU');
END
GO

/* ---------------------------------------------------------------------------
   6. CAC VIEW PHUC VU HIEN THI CHO TRONG THOI GIAN THUC, LICH SU VA DOI SOAT
   --------------------------------------------------------------------------- */

/* View 6.1: Suc chua chi tiet theo tung bai va tung loai xe (cho man hinh cong khai) */
CREATE OR ALTER VIEW dbo.vw_SucChuaChiTietTheoLoai AS
SELECT
    b.MaBaiGiuXe,
    b.MaBai,
    b.TenBai,
    b.ViTri,
    b.DangHoatDong,
    l.MaLoaiPhuongTien,
    l.MaLoai,
    l.TenLoai,
    COUNT(v.MaViTri) AS TongViTri,
    SUM(CASE WHEN v.TrangThai = 'DANG_SU_DUNG' THEN 1 ELSE 0 END) AS DangSuDung,
    SUM(CASE WHEN v.TrangThai = 'TRONG' THEN 1 ELSE 0 END) AS ConTrong,
    SUM(CASE WHEN v.TrangThai = 'BAO_TRI' THEN 1 ELSE 0 END) AS BaoTri
FROM dbo.BaiGiuXe b
JOIN dbo.ViTriGiuXe v ON v.MaBaiGiuXe = b.MaBaiGiuXe
JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien = v.MaLoaiPhuongTien
GROUP BY
    b.MaBaiGiuXe, b.MaBai, b.TenBai, b.ViTri, b.DangHoatDong,
    l.MaLoaiPhuongTien, l.MaLoai, l.TenLoai;
GO

/* View 6.2: Doi soat sai lech giua trang thai ViTriGiuXe va so VeGiuXe DANG_GUI */
CREATE OR ALTER VIEW dbo.vw_KiemTraSaiLech AS
SELECT
    b.MaBaiGiuXe,
    b.MaBai,
    b.TenBai,
    ISNULL(vt.ViTriDangSuDung, 0) AS ViTriDangSuDung,
    ISNULL(ve.VeDangGui, 0) AS VeDangGui,
    ISNULL(vt.ViTriDangSuDung, 0) - ISNULL(ve.VeDangGui, 0) AS DoLech
FROM dbo.BaiGiuXe b
LEFT JOIN (
    SELECT MaBaiGiuXe, COUNT(*) AS ViTriDangSuDung
    FROM dbo.ViTriGiuXe
    WHERE TrangThai = 'DANG_SU_DUNG'
    GROUP BY MaBaiGiuXe
) vt ON vt.MaBaiGiuXe = b.MaBaiGiuXe
LEFT JOIN (
    SELECT s.MaBaiGiuXe, COUNT(*) AS VeDangGui
    FROM dbo.VeGiuXe v
    JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
    WHERE v.TrangThai = 'DANG_GUI'
    GROUP BY s.MaBaiGiuXe
) ve ON ve.MaBaiGiuXe = b.MaBaiGiuXe;
GO

/* View 6.3: Lich su luot vao/ra day du */
CREATE OR ALTER VIEW dbo.vw_LichSuVaoRa AS
SELECT
    v.MaVe,
    v.MaSoVe,
    p.BienSo,
    l.MaLoai,
    l.TenLoai,
    b.MaBaiGiuXe,
    b.MaBai,
    b.TenBai,
    s.MaViTri,
    s.KyHieuViTri,
    cv.MaKyHieuCong AS CongVao,
    cr.MaKyHieuCong AS CongRa,
    v.ThoiGianVao,
    v.ThoiGianRa,
    v.TrangThai,
    v.GhiChuHieuChinh,
    tt.SoTien,
    tt.HinhThucThanhToan
FROM dbo.VeGiuXe v
JOIN dbo.PhuongTien p ON p.MaPhuongTien = v.MaPhuongTien
JOIN dbo.LoaiPhuongTien l ON l.MaLoaiPhuongTien = p.MaLoaiPhuongTien
JOIN dbo.ViTriGiuXe s ON s.MaViTri = v.MaViTri
JOIN dbo.BaiGiuXe b ON b.MaBaiGiuXe = s.MaBaiGiuXe
LEFT JOIN dbo.CongKiemSoat cv ON cv.MaCong = v.MaCongVao
LEFT JOIN dbo.CongKiemSoat cr ON cr.MaCong = v.MaCongRa
LEFT JOIN dbo.ThanhToan tt ON tt.MaVe = v.MaVe;
GO

/* ---------------------------------------------------------------------------
   7. KIEM TRA KET QUA SAU KHI CHAY
   --------------------------------------------------------------------------- */
SELECT N'Migration 02 thanh cong!' AS KetQua;
SELECT MaKyHieuCong, TenCong, Chieu, LoaiThietBi, DangHoatDong FROM dbo.CongKiemSoat ORDER BY MaKyHieuCong;
SELECT * FROM dbo.vw_KiemTraSaiLech ORDER BY MaBai;
GO
