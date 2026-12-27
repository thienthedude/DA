# Kiểm duyệt độc lập M0

**ĐẠT trong phạm vi M0 đã kiểm** — tìm giờ qua MVC, xếp hạng, lọc lịch xung đột, bộ mẫu SQL và kiểm thử nghiệp vụ. Có một phát hiện Medium, đã sửa và xác minh bằng ca hồi quy. Không còn phát hiện High hoặc Medium đang mở. Chưa kiểm tra trực quan bằng trình duyệt đồ họa.

| Vòng | Kết quả | Bằng chứng |
|---|---|---|
| 1. Ngữ cảnh | Đạt | Đối chiếu H01 mục 6–9, lộ trình 10 tuần, PI 4.2 và BR-01…06. M0 chỉ tra cứu. |
| 2. Phản hồi cũ | Đã sửa | Tuần 3 bổ sung use case hồ sơ bệnh nhân, ca làm và gợi ý. Lỗi xếp hạng dưới một phút đã tái kiểm. |
| 3. Build/test/CI | Đạt | .NET SDK 10.0.404 trên Linux, solution Debug/Release 0 lỗi, 0 cảnh báo. Bộ kiểm thử Release đạt 10/10, mã 0. Reviewer cũng build lại Web Debug/Release trên bản sao ngày 05/12, cả hai 0 lỗi/cảnh báo. |
| 4. Nghiệm thu | Đạt | Đã gửi GET / thật đến Kestrel. Mặc định chọn ngày mai theo UTC+7. Chuyên khoa 1, 09:00 trả 15 khung, khung đầu đúng 09:00 và có lý do. Lọc chuyên khoa 2, bác sĩ 3 còn 9 khung, tất cả của đúng bác sĩ. |
| 5. Hợp đồng | Đạt | Core/SQL thống nhất Pending, Confirmed, Cancelled. Hai trạng thái đầu giữ chỗ. Thử lịch liền kề, giao nhau, giờ đã qua và loại trùng. BR-05 được giao cho mốc ghi lịch. |
| 6. Kiến trúc | Đạt | Controller dùng IClinicSchedule và gọi SlotRanker.Suggest. Core nhận dữ liệu và giờ hiện tại qua tham số, kiểm thử độc lập với Web và SQL. |
| 7. Bảo vệ dữ liệu | Đạt trong M0 | HTTP trả 400 khi bác sĩ sai chuyên khoa, ngày 30/02 hoặc giờ 24:00; HTML có thông báo lỗi, không có kết quả. Debug/Production và Release/Development đều trả 503, không có form demo. |
| 8. Kiểm thử | Đạt | Bộ kiểm thử có luồng thành công, hết chỗ, trạng thái lịch, tính tất định, giờ tiếp giáp và hồi quy thứ tự đến giây. |
| 9. Giao diện | Đạt qua HTTP | Trang chính trả 200. Ngày ngoài phạm vi 2099-01-01 trả 200, có thông báo hết chỗ và 0 kết quả. CSS và JavaScript tham chiếu trong HTML trả 200. Chưa kiểm tra tương tác bàn phím và bố cục trực quan. |
| 10. Quy trình | Đạt trong phạm vi | Đã gửi phát hiện cho Core/QA và chạy lại đúng ví dụ. PR, CI và merge không áp dụng với gói mã nguồn độc lập. |

## Phát hiện đã xử lý

**Medium — BR-04.** Khi tìm lúc 09:00, Core từng xếp 08:59:01 trước 09:00:00 vì cắt phần giây trước khi so sánh. Chương trình kiểm tra độc lập trả mã 1. Tác giả đổi khóa xếp hạng sang độ lệch thời gian chính xác ở `src/Medilich.Core/SlotRanker.cs:61`. Sau sửa, thứ tự là 09:00:00 rồi 08:59:01, mã 0. Ca Ranking trong `tests/Medilich.Checks/Program.cs` bao phủ tình huống này.

**Góp ý kế hoạch — đã sửa.** Tuần 3 đã nêu hồ sơ bệnh nhân, ca làm và đề xuất lịch theo H01 mục 9.

## Bằng chứng SQL Server

Reviewer đối chiếu kết quả sáu lệnh trên SQL Server 2022 Developer 16.0.4325.4. Hai chu kỳ lược đồ → nạp mẫu → kiểm tra trên cùng CSDL đều trả mã 0. Seed lần hai nhận diện bộ mẫu đã nạp. Mỗi lần đều có 61 tài khoản (1 Admin, 10 Doctor, 50 Patient), 5 chuyên khoa, 10 bác sĩ, 50 bệnh nhân, 50 ca và 100 hẹn. Có 34 Pending, 33 Confirmed, 33 Cancelled, chia đều 20 hẹn/ngày trong 5 ngày. Đầu SHA-256 của ba script đã kiểm lần lượt là `5619436854bd`, `2a12126ddcb7`, `e71a66f5d7d6`.

## Ba lượt tự soát và điều kiện bàn giao

1. Đối chiếu từng tiêu chí với H01 và BR-01…06, giữ các phần xác thực, phân quyền hồ sơ và ghi giao dịch ở mốc sau.
2. Kiểm lại mã thoát trước/sau sửa, thứ tự trả về, sáu kết quả SQL và HTTP 200/400/503; phân biệt bằng chứng chạy với đọc mã.
3. Rà lại mức độ phát hiện và phạm vi môi trường. HTTP chạy trên Linux. Chromium thiếu binary, WebKit MiniBrowser thiếu màn hình hiển thị. Windows và Android chưa được dùng để kiểm thử.

Bằng chứng thu ngày 04–05/12/2026. Khi gói nguồn được tạo lại, đối chiếu kết quả kiểm tra bản đóng gói ở tài liệu bàn giao.
