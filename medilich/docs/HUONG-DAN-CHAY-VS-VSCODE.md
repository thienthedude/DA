# Hướng dẫn cài đặt và chạy CareFlow (Windows `.bat`, Android Emulator, VS Community & VS Code)

## Yêu cầu
- **.NET SDK 10.0** trở lên (`dotnet --version`).
- Mặc định ở chế độ `Development`, `CareFlow.Web` dùng **SQLite** (`src/CareFlow.Web/App_Data/careflow.db`) với chế độ sạch `SeedMode = "Minimal"` (tự khởi tạo/nâng cấp bảng, đủ danh mục chuyên khoa/bác sĩ/tài khoản 4 vai trò và **0 lịch hẹn giả**). Khi cần nạp bộ dữ liệu minh họa đầy đủ `PI 4.2` (62 tài khoản, 50 bệnh nhân, >100 lịch hẹn), đăng nhập Admin và bấm nút 1 chạm tại **`/Admin/SystemTools`** (hoặc đổi `SeedMode` thành `"FullSample"`).
- Khi chuyển sang **SQL Server 2019+ / LocalDB**: chạy `database/001-careflow-schema.sql` và đổi `CareFlow:DatabaseProvider` thành `"SqlServer"` trong `appsettings.Development.json` / `appsettings.json`.

## 1. Chạy nhanh 1 chạm bằng Windows `.bat`
- Nhấp đúp **`CareFlow.bat`** (ở thư mục `Medilich-M0`) hoặc **`medilich/careflow-launcher.bat`** để mở menu điều khiển:
  - `[1]` Chạy trực tiếp trên Windows (`medilich/run-windows.bat`): tự build nếu chưa có file chạy, bật máy chủ tại `http://localhost:5080` và tự mở trình duyệt.
  - `[2]` Chạy trên **Android Emulator** (`medilich/run-android-emu.bat`): tự tìm Android SDK/AVD, bật Emulator, khởi chạy `CareFlow.Web` với profile `android-emu` (`http://0.0.0.0:5080`), tự chạy `adb reverse tcp:5080 tcp:5080` và mở thẳng CareFlow dạng ứng dụng **Mobile PWA** (có thanh Bottom Nav 4 tab theo vai trò).
  - `[3]` Biên dịch toàn bộ Solution.
  - `[4]` Chạy toàn bộ kiểm thử (`CareFlow.Checks` + `CareFlow.Tests`).

> **Mẹo cài CareFlow như App riêng trên Android Emulator:** Khi CareFlow mở trong Chrome trên Emulator (`http://localhost:5080`), bấm biểu tượng **`⋮` → Add to Home screen / Install app** để ghim biểu tượng **CareFlow** chạy toàn màn hình (`standalone`) nhờ `manifest.webmanifest` và `sw.js`.

### Chuẩn bị Android Emulator (nếu máy chưa có AVD)
- **Cách nhanh với Android CLI**: chạy trong PowerShell:
  ```powershell
  curl -fsSL https://dl.google.com/android/cli/latest/windows_x86_64/install.cmd -o "$env:TEMP\i.cmd"; & "$env:TEMP\i.cmd"
  android emulator create
  ```
  *(Hoặc mở bảng **Android Device Hub** trong IDE / **Device Manager** trong Android Studio để tạo 1 AVD.)*

## 2. Visual Studio Community (2022 / 2026)
1. Mở **`CareFlow.sln`** (hỗ trợ cả VS 2022 và VS 2026) hoặc **`CareFlow.slnx`** (VS 2026).
2. Nhấp phải vào **`CareFlow.Web`** → **Set as Startup Project**.
3. Chọn profile **`http`** (`http://localhost:5080`) hoặc **`android-emu`** (`http://0.0.0.0:5080`) và nhấn **F5**.
4. Mở **Test → Test Explorer → Run All Tests** để chạy toàn bộ `CareFlow.Tests`.

## 3. Visual Studio Code
1. Cài extension **C# Dev Kit** (`ms-dotnettools.csdevkit`).
2. Mở thư mục `medilich` (hoặc thư mục cha `Medilich-M0`).
3. Nhấn **F5** để chạy cấu hình `Chạy CareFlow Web + API (Development)` trong `.vscode/launch.json`.
4. Nhấn `Ctrl+Shift+P` → **Tasks: Run Test Task** để chạy bộ kiểm thử xUnit.

## 4. Cấu hình Trợ lý đặt lịch Gemini Flash (tùy chọn)
Trợ lý đặt lịch CareFlow hỗ trợ chọn chuyên khoa, tìm khung giờ trống thật và hướng dẫn đặt lịch ngay trên giao diện Khách / Bệnh nhân. Bạn có thể cấu hình khóa API Gemini Flash theo **1 trong 2 cách an toàn** dưới đây (tuyệt đối không ghi trực tiếp khóa API vào mã nguồn hay `appsettings.json`):

- **Cách 1 — Biến môi trường `GEMINI_API_KEY` (khuyên dùng):**
  - PowerShell (phiên hiện tại):
    ```powershell
    $env:GEMINI_API_KEY = "YOUR_GEMINI_API_KEY"
    ```
  - Lưu lâu dài cho tài khoản Windows:
    ```powershell
    setx GEMINI_API_KEY "YOUR_GEMINI_API_KEY"
    ```
    *(Mở lại terminal/IDE sau khi chạy `setx` để nhận biến môi trường mới.)*

- **Cách 2 — Tệp cấu hình cục bộ `src/CareFlow.Web/appsettings.Local.json`:**
  Tệp `appsettings.Local.json` (và `appsettings.*.Local.json`) đã được khai báo trong `.gitignore` nên không bị đẩy lên Git. Tạo tệp `src/CareFlow.Web/appsettings.Local.json` với nội dung:
  ```json
  {
    "CareFlow": {
      "Gemini": {
        "ApiKey": "YOUR_GEMINI_API_KEY",
        "Model": "gemini-2.5-flash"
      }
    }
  }
  ```

> **Lưu ý khi không cấu hình khóa API:** Nếu không thiết lập `GEMINI_API_KEY` hoặc khi mất kết nối tới dịch vụ Gemini, trợ lý sẽ **tự động chuyển sang chế độ hỗ trợ cục bộ (offline fallback)** — vẫn tra cứu khung giờ trống thật, gợi ý bác sĩ/chuyên khoa và hướng dẫn quy trình đặt lịch bình thường mà không làm gián đoạn ứng dụng.
