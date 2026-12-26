/*
 NTU SMART PARKING - DATABASE
 Tao moi database NTU_SmartParking. KHONG sua/xoa NTU_GiuXe.
*/
USE master;
GO
IF DB_ID(N'NTU_SmartParking') IS NOT NULL
    THROW 51000, 'Database NTU_SmartParking da ton tai. Script dung de tranh ghi de du lieu.', 1;
GO
CREATE DATABASE NTU_SmartParking;
GO
USE NTU_SmartParking;
GO

/* Tao bang moi trong database vua tao; khong drop bang cu */

CREATE TABLE dbo.VaiTro(
    MaVaiTro INT IDENTITY(1,1) PRIMARY KEY,
    TenVaiTro VARCHAR(30) NOT NULL UNIQUE,
    MoTa NVARCHAR(200) NULL
);
CREATE TABLE dbo.NguoiDung(
    MaNguoiDung INT IDENTITY(1,1) PRIMARY KEY,
    TenDangNhap NVARCHAR(100) NOT NULL UNIQUE,
    MatKhauHash NVARCHAR(500) NOT NULL,
    HoTen NVARCHAR(150) NOT NULL,
    MaVaiTro INT NOT NULL,
    DangHoatDong BIT NOT NULL CONSTRAINT DF_NguoiDung_HoatDong DEFAULT 1,
    NgayTao DATETIME2 NOT NULL CONSTRAINT DF_NguoiDung_NgayTao DEFAULT SYSDATETIME(),
    CONSTRAINT FK_NguoiDung_VaiTro FOREIGN KEY(MaVaiTro) REFERENCES dbo.VaiTro(MaVaiTro)
);
CREATE TABLE dbo.BaiGiuXe(
    MaBaiGiuXe INT IDENTITY(1,1) PRIMARY KEY,
    MaBai VARCHAR(20) NOT NULL UNIQUE,
    TenBai NVARCHAR(150) NOT NULL,
    ViTri NVARCHAR(250) NULL,
    DangHoatDong BIT NOT NULL CONSTRAINT DF_BaiGiuXe_HoatDong DEFAULT 1
);
CREATE TABLE dbo.LoaiPhuongTien(
    MaLoaiPhuongTien INT IDENTITY(1,1) PRIMARY KEY,
    MaLoai VARCHAR(20) NOT NULL UNIQUE,
    TenLoai NVARCHAR(80) NOT NULL
);
CREATE TABLE dbo.BangGia(
    MaBangGia INT IDENTITY(1,1) PRIMARY KEY,
    MaLoaiPhuongTien INT NOT NULL,
    DonGiaTheoGio DECIMAL(12,2) NOT NULL CHECK(DonGiaTheoGio >= 0),
    HieuLucTu DATETIME2 NOT NULL,
    HieuLucDen DATETIME2 NULL,
    DangApDung BIT NOT NULL CONSTRAINT DF_BangGia_ApDung DEFAULT 1,
    CONSTRAINT FK_BangGia_Loai FOREIGN KEY(MaLoaiPhuongTien) REFERENCES dbo.LoaiPhuongTien(MaLoaiPhuongTien),
    CONSTRAINT CK_BangGia_ThoiHan CHECK(HieuLucDen IS NULL OR HieuLucDen >= HieuLucTu)
);
CREATE TABLE dbo.ViTriGiuXe(
    MaViTri INT IDENTITY(1,1) PRIMARY KEY,
    MaBaiGiuXe INT NOT NULL,
    MaLoaiPhuongTien INT NOT NULL,
    KyHieuViTri VARCHAR(30) NOT NULL,
    TrangThai VARCHAR(20) NOT NULL CONSTRAINT DF_ViTri_TrangThai DEFAULT 'TRONG',
    CONSTRAINT FK_ViTri_Bai FOREIGN KEY(MaBaiGiuXe) REFERENCES dbo.BaiGiuXe(MaBaiGiuXe),
    CONSTRAINT FK_ViTri_Loai FOREIGN KEY(MaLoaiPhuongTien) REFERENCES dbo.LoaiPhuongTien(MaLoaiPhuongTien),
    CONSTRAINT UQ_ViTri_Bai_KyHieu UNIQUE(MaBaiGiuXe,KyHieuViTri),
    CONSTRAINT CK_ViTri_TrangThai CHECK(TrangThai IN ('TRONG','DANG_SU_DUNG','BAO_TRI'))
);
CREATE TABLE dbo.PhuongTien(
    MaPhuongTien BIGINT IDENTITY(1,1) PRIMARY KEY,
    MaLoaiPhuongTien INT NOT NULL,
    BienSo NVARCHAR(60) NOT NULL UNIQUE,
    GhiChu NVARCHAR(400) NULL,
    NgayTao DATETIME2 NOT NULL CONSTRAINT DF_PhuongTien_NgayTao DEFAULT SYSDATETIME(),
    CONSTRAINT FK_PhuongTien_Loai FOREIGN KEY(MaLoaiPhuongTien) REFERENCES dbo.LoaiPhuongTien(MaLoaiPhuongTien)
);
CREATE TABLE dbo.VeGiuXe(
    MaVe BIGINT IDENTITY(1,1) PRIMARY KEY,
    MaSoVe VARCHAR(40) NOT NULL UNIQUE,
    MaPhuongTien BIGINT NOT NULL,
    MaViTri INT NOT NULL,
    NhanVienNhanXe INT NOT NULL,
    ThoiGianVao DATETIME2 NOT NULL CONSTRAINT DF_Ve_ThoiGianVao DEFAULT SYSDATETIME(),
    NhanVienTraXe INT NULL,
    ThoiGianRa DATETIME2 NULL,
    TrangThai VARCHAR(20) NOT NULL CONSTRAINT DF_Ve_TrangThai DEFAULT 'DANG_GUI',
    MaBangGia INT NOT NULL,
    CONSTRAINT FK_Ve_PhuongTien FOREIGN KEY(MaPhuongTien) REFERENCES dbo.PhuongTien(MaPhuongTien),
    CONSTRAINT FK_Ve_ViTri FOREIGN KEY(MaViTri) REFERENCES dbo.ViTriGiuXe(MaViTri),
    CONSTRAINT FK_Ve_NhanVienNhan FOREIGN KEY(NhanVienNhanXe) REFERENCES dbo.NguoiDung(MaNguoiDung),
    CONSTRAINT FK_Ve_NhanVienTra FOREIGN KEY(NhanVienTraXe) REFERENCES dbo.NguoiDung(MaNguoiDung),
    CONSTRAINT FK_Ve_BangGia FOREIGN KEY(MaBangGia) REFERENCES dbo.BangGia(MaBangGia),
    CONSTRAINT CK_Ve_TrangThai CHECK(TrangThai IN ('DANG_GUI','DA_TRA')),
    CONSTRAINT CK_Ve_ThoiGian CHECK(ThoiGianRa IS NULL OR ThoiGianRa >= ThoiGianVao)
);
CREATE UNIQUE INDEX UX_Ve_PhuongTien_DangGui ON dbo.VeGiuXe(MaPhuongTien) WHERE TrangThai='DANG_GUI';
CREATE UNIQUE INDEX UX_Ve_ViTri_DangGui ON dbo.VeGiuXe(MaViTri) WHERE TrangThai='DANG_GUI';
CREATE INDEX IX_Ve_ThoiGianVao ON dbo.VeGiuXe(ThoiGianVao);
CREATE TABLE dbo.ThanhToan(
    MaThanhToan BIGINT IDENTITY(1,1) PRIMARY KEY,
    MaVe BIGINT NOT NULL UNIQUE,
    SoTien DECIMAL(12,2) NOT NULL CHECK(SoTien >= 0),
    ThoiGianThanhToan DATETIME2 NOT NULL CONSTRAINT DF_ThanhToan_ThoiGian DEFAULT SYSDATETIME(),
    HinhThucThanhToan NVARCHAR(50) NOT NULL,
    NhanVienThu INT NOT NULL,
    CONSTRAINT FK_ThanhToan_Ve FOREIGN KEY(MaVe) REFERENCES dbo.VeGiuXe(MaVe),
    CONSTRAINT FK_ThanhToan_NguoiDung FOREIGN KEY(NhanVienThu) REFERENCES dbo.NguoiDung(MaNguoiDung)
);
GO

INSERT dbo.VaiTro(TenVaiTro,MoTa) VALUES
('QUAN_TRI_VIEN',N'Quản trị toàn hệ thống'),
('NHAN_VIEN',N'Tiếp nhận xe, trả xe và thanh toán');
INSERT dbo.NguoiDung(TenDangNhap,MatKhauHash,HoTen,MaVaiTro) VALUES
(N'admin_demo',N'PBKDF2-SHA256$210000$ABEiM0RVZneImaq7zN3u/w==$hPreuLQl+UtzhYmXbfHn6UgxMPJv7dTRdS+zLM38LXw=',N'Quản trị viên',1),
(N'nhanvien_demo',N'PBKDF2-SHA256$210000$/+7dzLuqmYh3ZlVEMyIRAA==$03aK4KqJlbDetN5eNJbsyj3QtUmXwyWK/ggDwxP7NPU=',N'Nhân viên',2);
INSERT dbo.BaiGiuXe(MaBai,TenBai,ViTri) VALUES
('BAI_A',N'Bãi giữ xe A',N'Trường Đại học Nha Trang'),
('BAI_B',N'Bãi giữ xe B',N'Trường Đại học Nha Trang');
INSERT dbo.LoaiPhuongTien(MaLoai,TenLoai) VALUES
('XE_MAY',N'Xe máy'),('XE_DAP',N'Xe đạp'),('O_TO',N'Ô tô');

DECLARE @A INT=(SELECT MaBaiGiuXe FROM dbo.BaiGiuXe WHERE MaBai='BAI_A');
DECLARE @B INT=(SELECT MaBaiGiuXe FROM dbo.BaiGiuXe WHERE MaBai='BAI_B');
DECLARE @XM INT=(SELECT MaLoaiPhuongTien FROM dbo.LoaiPhuongTien WHERE MaLoai='XE_MAY');
DECLARE @XD INT=(SELECT MaLoaiPhuongTien FROM dbo.LoaiPhuongTien WHERE MaLoai='XE_DAP');
DECLARE @OTO INT=(SELECT MaLoaiPhuongTien FROM dbo.LoaiPhuongTien WHERE MaLoai='O_TO');

INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @A,@XM,'A-XM-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2),(3),(4),(5),(6),(7),(8)) x(n);
INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @A,@XD,'A-XD-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2),(3),(4)) x(n);
INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @A,@OTO,'A-OTO-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2)) x(n);
INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @B,@XM,'B-XM-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2),(3),(4),(5),(6),(7),(8)) x(n);
INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @B,@XD,'B-XD-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2),(3),(4)) x(n);
INSERT dbo.ViTriGiuXe(MaBaiGiuXe,MaLoaiPhuongTien,KyHieuViTri)
SELECT @B,@OTO,'B-OTO-'+RIGHT('00'+CAST(n AS VARCHAR(2)),2) FROM (VALUES(1),(2)) x(n);

INSERT dbo.BangGia(MaLoaiPhuongTien,DonGiaTheoGio,HieuLucTu,DangApDung)
VALUES (@XM,5000,SYSDATETIME(),1),(@XD,2000,SYSDATETIME(),1),(@OTO,15000,SYSDATETIME(),1);
GO

/* View Tổng hợp sức chứa */
CREATE VIEW dbo.vw_SucChuaBaiXe AS
SELECT b.MaBaiGiuXe,b.MaBai,b.TenBai,b.ViTri,b.DangHoatDong,
       COUNT(v.MaViTri) AS TongViTri,
       SUM(CASE WHEN v.TrangThai='DANG_SU_DUNG' THEN 1 ELSE 0 END) AS DangSuDung,
       SUM(CASE WHEN v.TrangThai='TRONG' THEN 1 ELSE 0 END) AS ConTrong,
       SUM(CASE WHEN v.TrangThai='BAO_TRI' THEN 1 ELSE 0 END) AS BaoTri
FROM dbo.BaiGiuXe b LEFT JOIN dbo.ViTriGiuXe v ON v.MaBaiGiuXe=b.MaBaiGiuXe
GROUP BY b.MaBaiGiuXe,b.MaBai,b.TenBai,b.ViTri,b.DangHoatDong;
GO
SELECT 'NTU_SmartParking database created' AS KetQua;
SELECT name FROM sys.tables ORDER BY name;
GO
