# Xác minh bản mã ngày 05/12/2026

Các ca HTTP do agent Web thực hiện trên mã nguồn khôi phục từ gói Web đã lưu. Với .NET SDK 10.0.404, cả Debug và Release đều build với 0 lỗi và 0 cảnh báo. Debug + Development trả 200 cho trang chủ và kết quả ngày mai theo UTC+7. Bộ lọc bác sĩ trả đúng chuyên khoa. Bác sĩ sai khoa, ngày giờ không hợp lệ và tham số lặp trả 400. Ngày đã qua và ngày 9999-12-31 trả 200 với trạng thái không có khung phù hợp. CSS và JavaScript trả 200. Debug môi trường mặc định và Release ở cả Development lẫn môi trường mặc định trả 503 vì chưa cấu hình nguồn lịch.

Kiểm tra trên Linux qua HTTP. Chưa kiểm tra trực quan trên trình duyệt hoặc chạy trực tiếp trên Windows. Phần tìm giờ sử dụng dữ liệu trong bộ nhớ. Chưa triển khai giao dịch đặt lịch và kiểm thử hai người tranh chỗ.
