# Bãi Giữ Xe Thông Minh — Đại học Nha Trang

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-Express-CC2927?logo=microsoftsqlserver&logoColor=white)
![FastAPI](https://img.shields.io/badge/FastAPI-ONNX%20ALPR-009688?logo=fastapi&logoColor=white)
![SSE](https://img.shields.io/badge/Realtime-SSE-2B2922)
![License](https://img.shields.io/badge/License-MIT-blue)

Ứng dụng Web nội bộ quản lý bãi giữ xe thông minh (**Đồ án Cơ sở ngành — Trường Đại học Nha Trang**), xây dựng bằng **ASP.NET Core 8 Minimal API**, **SQL Server**, **Vanilla JS SPA** và dịch vụ nhận diện biển số cục bộ **FastAPI + fast-alpr (ONNX)**.

> **Sinh viên thực hiện:** Phan Võ Nhật Trường (`65134603`)  
> **Giảng viên hướng dẫn:** ThS. Trần Viết Thi

---

## Tính năng chính

- **Vào/ra xe & cấp phiếu QR:** Tiếp nhận xe máy, ô tô, xe đạp; khóa đồng thời mức hàng SQL (`UPDLOCK, READPAST, ROWLOCK`) chống cấp trùng chỗ; sinh mã QR dạng SVG và in biên lai thanh toán.
- **Phân luồng vào/ra (`LuongKiemSoat`):** Mỗi bãi mặc định có **2 luồng vào – 2 luồng ra**; Quản trị viên có thể tạo thêm hoặc xóa/ẩn mềm luồng; hệ thống lưu vết `MaLuongVao` / `MaLuongRa` trên từng vé.
- **Nhận diện biển số cục bộ (ONNX):** Dịch vụ FastAPI (`alpr_ai_service`, cổng `8000`) chạy `fast-alpr[onnx]` (YOLOv9 + OCR) trực tiếp trên CPU, chuẩn hóa biển số Việt Nam (TT24/2023) và cho phép sửa tay trước khi lưu.
- **Đồng bộ thời gian thực (SSE):** `ParkingEventBus` đẩy sự kiện qua `GET /api/events/stream` giúp nhiều tab/máy trạm tự cập nhật chỗ trống, sơ đồ bãi, luồng và bảng giá mà không cần tải lại trang.
- **Lịch sử & Giải phóng xe ngoại lệ:** Lọc lịch sử theo mã vé, biển số, trạng thái, ngày; đóng vé ngoại lệ (quên quẹt ra, xe bỏ lại) kèm nhật ký đối soát `HieuChinhSaiLech`.
- **Bảng giá linh hoạt & Báo cáo ngày:** Hỗ trợ tính phí theo chu kỳ (`Giờ / Phút / Giây / Ngày`) hoặc theo mốc `00:00`; ẩn mềm giá cũ đã gắn vé; thống kê lượt xe và doanh thu theo ngày.
- **Bảo mật & Phân quyền (RBAC):** Cookie `HttpOnly` + `SameSite=Lax`, băm mật khẩu `PBKDF2-SHA256` (600.000 vòng lặp), thu hồi phiên tức thì khi khóa tài khoản qua `OnValidatePrincipal`.

## Phân quyền hệ thống

| Nhóm chức năng | Nhân viên (`NHAN_VIEN`) | Quản trị viên (`QUAN_TRI_VIEN`) |
| :--- | :--- | :--- |
| Vào/ra xe, Quét biển số, Xe đang gửi, In QR/Biên lai | Có | Có |
| Tra cứu Lịch sử & Giải phóng xe ngoại lệ | Có | Có |
| Sơ đồ bãi xe & Phân luồng vào/ra | Chỉ xem | Xem + Thêm bãi, chỉnh sức chứa, bảo trì, thêm/xóa luồng |
| Bảng giá gửi xe | Chỉ xem giá đang áp dụng | Xem lịch sử + Đổi giá + Xóa/ẩn mức giá cũ |
| Báo cáo doanh thu ngày & Quản lý tài khoản | Không | Toàn quyền |

## Công nghệ sử dụng

| Thành phần | Công nghệ / Thư viện |
| :--- | :--- |
| Backend Web API | ASP.NET Core 8 Minimal API (C#), ADO.NET (`Microsoft.Data.SqlClient`) |
| Cơ sở dữ liệu | Microsoft SQL Server Express (`NTU_SmartParking` — 11 bảng nghiệp vụ) |
| Giao diện (SPA) | HTML5, CSS3, Vanilla JavaScript, EventSource (SSE) |
| Nhận diện biển số | Python 3.11, FastAPI, Uvicorn, `fast-alpr[onnx]`, OpenCV |
| Mã QR & Bảo mật | `QRCoder` (SVG), `PBKDF2-SHA256`, Cookie Authentication |

## Cấu trúc thư mục

```text
SmartParking/
├── Backend/
│   ├── Program.cs                  # Minimal API, Cookie Auth, SSE EventBus, auto-migration
│   ├── Admin.cs                    # API quản trị bãi, sức chứa, phân luồng, bảng giá, tài khoản
│   ├── SmartParking.csproj
│   ├── appsettings.json            # Chuỗi kết nối SQL Server & cấu hình dịch vụ ALPR
│   └── wwwroot/
│       ├── index.html              # Giao diện SPA Bãi Giữ Xe Thông Minh
│       ├── css/app.css
│       ├── js/app.js
│       └── img/ntu-logo.png
├── alpr_ai_service/
│   ├── app/
│   │   ├── main.py                 # FastAPI server (cổng 8000)
│   │   └── core/                   # detector.py, ocr_engine.py, postprocessor.py
│   └── requirements.txt
├── Database/
│   └── 01_Setup_Full.sql           # Kịch bản khởi tạo CSDL NTU_SmartParking
├── start_smartparking.bat          # Khởi chạy nhanh cả ALPR (8000) và Web (5555)
├── .gitignore
└── README.md
```

## Cài đặt và chạy dự án (Windows)

### 1. Yêu cầu môi trường
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Python 3.11](https://www.python.org/downloads/)
- [Microsoft SQL Server Express](https://www.microsoft.com/sql-server/sql-server-downloads)

### 2. Khởi tạo cơ sở dữ liệu
1. Mở SQL Server Management Studio (SSMS) và chạy tệp `Database/01_Setup_Full.sql` để tạo CSDL `NTU_SmartParking`.
2. Kiểm tra lại chuỗi kết nối `ConnectionStrings:DefaultConnection` trong `Backend/appsettings.json` cho khớp tên instance SQL Server trên máy bạn (mặc định `.\SQLEXPRESS`).
3. Khi Backend khởi chạy lần đầu, hàm `EnsureReconciliationSchema()` sẽ tự động tạo thêm bảng `LuongKiemSoat` (kèm 2 luồng vào – 2 luồng ra mặc định cho mỗi bãi) và `HieuChinhSaiLech` nếu chưa có.

### 3. Cài đặt thư viện (chạy một lần tại thư mục gốc)
```powershell
py -3.11 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r .\alpr_ai_service\requirements.txt
cd Backend
dotnet restore
```
*(Lần đầu quét ảnh, `fast-alpr` sẽ tự tải trọng số mô hình ONNX về cache cục bộ; từ lần sau chạy hoàn toàn offline.)*

### 4. Khởi chạy hệ thống
- **Cách 1 (Nhanh nhất):** Nhấp đúp `start_smartparking.bat` ở thư mục gốc để bật đồng thời dịch vụ ALPR (cổng `8000`) và Web (cổng `5555`).
- **Cách 2 (Chạy thủ công 2 cửa sổ PowerShell):**
  ```powershell
  # Cửa sổ 1 (tại thư mục gốc)
  .\.venv\Scripts\python.exe -m uvicorn alpr_ai_service.app.main:app --host 127.0.0.1 --port 8000

  # Cửa sổ 2 (tại thư mục Backend)
  cd Backend
  dotnet run --urls http://localhost:5555
  ```
- Truy cập trình duyệt tại: **`http://localhost:5555`**

### 5. Tài khoản demo
| Vai trò | Tên đăng nhập | Mật khẩu |
| :--- | :--- | :--- |
| Quản trị viên | `admin_demo` | `Admin@12345` |
| Nhân viên bãi xe | `nhanvien_demo` | `NhanVien@12345` |

## Hạn chế hiện tại & Hướng phát triển
- Chưa kết nối phần cứng vật lý (barie, đầu đọc thẻ RFID, camera IP luồng RTSP trực tiếp); hiện vận hành bằng ảnh tĩnh và mô phỏng nhiều luồng trên trình duyệt.
- Chưa có trang hiển thị chỗ trống công khai (`/display`) không cần đăng nhập đặt tại cổng bãi và chưa có kiểm thử tải tự động cường độ cao.
- Hướng phát triển: tích hợp camera RTSP + cảm biến vòng từ, màn hình công khai SSE và thanh toán VietQR động.

## Giấy phép
Dự án phục vụ mục đích học tập và nghiên cứu, phát hành theo giấy phép [MIT](LICENSE).
