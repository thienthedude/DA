using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class ApiDocsController : Controller
{
    [HttpGet("/api/docs")]
    [HttpGet("/swagger")]
    public IActionResult Index() => View();

    [HttpGet("/openapi/v1.json")]
    public IActionResult OpenApiSpec()
    {
        var spec = new
        {
            openapi = "3.0.3",
            info = new
            {
                title = "CareFlow Intelligent Scheduling API",
                version = "3.0.0",
                description = "REST API dùng chung tầng CareFlow.Application với Website MVC & SignalR Real-Time Hub (/hubs/schedule). Không thực hiện chẩn đoán bệnh hoặc khuyến nghị điều trị."
            },
            paths = new Dictionary<string, object>
            {
                ["/api/v1/time"] = new { get = new { summary = "Lấy đồng hồ thời gian thực máy chủ (UTC+7)", tags = new[] { "Runtime" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/schedule/specialties"] = new { get = new { summary = "Danh sách chuyên khoa", tags = new[] { "Schedule" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/schedule/doctors"] = new { get = new { summary = "Danh sách bác sĩ đang hoạt động", tags = new[] { "Schedule" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/schedule/slots"] = new
                {
                    get = new
                    {
                        summary = "Đề xuất & xếp hạng khung giờ thông minh (MatchScore 0-100 + Fallback 7 ngày)",
                        tags = new[] { "Schedule" },
                        parameters = new object[]
                        {
                            new { name = "specialtyId", @in = "query", required = true, schema = new { type = "integer" } },
                            new { name = "doctorId", @in = "query", required = false, schema = new { type = "integer" } },
                            new { name = "day", @in = "query", required = false, schema = new { type = "string", example = "2026-12-07" } },
                            new { name = "preferredTime", @in = "query", required = false, schema = new { type = "string", example = "09:00" } },
                            new { name = "mode", @in = "query", required = false, schema = new { type = "string", example = "Balanced" } }
                        },
                        responses = new Dictionary<string, object> { ["200"] = new { description = "Danh sách khung giờ gợi ý" }, ["400"] = new { description = "Tham số không hợp lệ" } }
                    }
                },
                ["/api/v1/bookings"] = new { post = new { summary = "Đặt lịch khám nguyên tử (BR-05 · Chống trùng đồng thời)", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["201"] = new { description = "Created" }, ["409"] = new { description = "Xung đột khung giờ / đồng thời" } } } },
                ["/api/v1/bookings/mine"] = new { get = new { summary = "Danh sách lịch hẹn của bệnh nhân đang đăng nhập", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/bookings/{id}/reschedule"] = new { put = new { summary = "Đổi khung giờ nguyên tử (có kiểm tra ConcurrencyStamp)", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" }, ["409"] = new { description = "Xung đột" } } } },
                ["/api/v1/bookings/{id}/confirm"] = new { post = new { summary = "Bác sĩ / Admin xác nhận lịch khám", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" }, ["403"] = new { description = "Forbidden" } } } },
                ["/api/v1/bookings/{id}/cancel"] = new { post = new { summary = "Hủy lịch khám & giải phóng khung giờ (tự báo Hàng chờ thông minh)", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/bookings/{id}/checkin"] = new { post = new { summary = "Đánh dấu tiếp đón bệnh nhân tại phòng khám (StaffOnly)", tags = new[] { "Bookings" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/lookup"] = new { get = new { summary = "Tra cứu nhanh lịch hẹn bằng mã CF-... và 4 số cuối SĐT (yêu cầu đăng nhập)", tags = new[] { "Lookup" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" }, ["404"] = new { description = "Not Found" } } } },
                ["/api/v1/notifications"] = new { get = new { summary = "Danh sách thông báo Real-Time của người dùng đăng nhập", tags = new[] { "Notifications" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/search/quick"] = new { get = new { summary = "Tìm kiếm toàn cục Ctrl+K theo phân quyền vai trò", tags = new[] { "Search" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/waitlist"] = new { post = new { summary = "Đăng ký hàng chờ thông minh khi ngày/bác sĩ kín chỗ (PatientOnly)", tags = new[] { "Waitlist" }, responses = new Dictionary<string, object> { ["201"] = new { description = "Created" } } } },
                ["/api/v1/admin/patients/{id}/summary"] = new { get = new { summary = "Hồ sơ Bệnh nhân 360° kèm lịch sử đặt khám (AdminOnly)", tags = new[] { "Admin" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/analytics/dashboard"] = new { get = new { summary = "Số liệu thống kê runtime cho Admin Dashboard", tags = new[] { "Analytics" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/audit/recent"] = new { get = new { summary = "Nhật ký hoạt động hệ thống theo thời gian thực", tags = new[] { "Audit" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/queue/board"] = new { get = new { summary = "Bảng gọi số phòng chờ theo thời gian thực (yêu cầu đăng nhập)", tags = new[] { "Queue" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/queue/checkin"] = new { post = new { summary = "Tiếp đón tại quầy bằng mã phiếu hẹn hoặc chuỗi QR và cấp số thứ tự (StaffOnly)", tags = new[] { "Queue" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/outbox/run-reminders"] = new { post = new { summary = "Quét và gửi ngay thông báo nhắc lịch 24h/2h đến hạn (AdminOnly)", tags = new[] { "Outbox" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } },
                ["/api/v1/feedback"] = new { post = new { summary = "Gửi đánh giá 1-5 sao trải nghiệm đặt lịch và đón tiếp (PatientOnly)", tags = new[] { "Feedback" }, responses = new Dictionary<string, object> { ["200"] = new { description = "OK" } } } }
            }
        };

        return Json(spec);
    }
}
