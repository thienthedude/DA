using System.Globalization;
using System.Text;

namespace CareFlow.Domain;

public static class CalendarIcsBuilder
{
    public static string BuildAppointmentIcs(
        string bookingCode,
        DateTime startVietnam,
        DateTime endVietnam,
        string doctorName,
        string specialtyName,
        string clinicRoom,
        string patientName,
        string reason,
        DateTimeOffset utcNow)
    {
        var inv = CultureInfo.InvariantCulture;
        var dtStamp = utcNow.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", inv);
        var dtStart = startVietnam.ToString("yyyyMMdd'T'HHmmss", inv);
        var dtEnd = endVietnam.ToString("yyyyMMdd'T'HHmmss", inv);
        var summary = Escape($"Lịch khám CareFlow · {specialtyName} ({doctorName})");
        var location = Escape($"Phòng {clinicRoom} · Hệ thống phòng khám CareFlow");
        var description = Escape(
            $"Mã lịch hẹn: {bookingCode}\n" +
            $"Bệnh nhân: {patientName}\n" +
            $"Bác sĩ: {doctorName} ({specialtyName})\n" +
            $"Phòng khám: {clinicRoom}\n" +
            $"Ghi chú: {(string.IsNullOrWhiteSpace(reason) ? "Khám ngoại trú theo hẹn" : reason)}\n" +
            "Vui lòng có mặt trước giờ hẹn 10-15 phút và xuất trình mã phiếu hẹn.");

        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//CareFlow//Intelligent Scheduling v2//VI\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("METHOD:PUBLISH\r\n");
        sb.Append("BEGIN:VTIMEZONE\r\n");
        sb.Append("TZID:Asia/Ho_Chi_Minh\r\n");
        sb.Append("BEGIN:STANDARD\r\n");
        sb.Append("DTSTART:19700101T000000\r\n");
        sb.Append("TZOFFSETFROM:+0700\r\n");
        sb.Append("TZOFFSETTO:+0700\r\n");
        sb.Append("TZNAME:+07\r\n");
        sb.Append("END:STANDARD\r\n");
        sb.Append("END:VTIMEZONE\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append($"UID:{Escape(bookingCode)}@careflow.local\r\n");
        sb.Append($"DTSTAMP:{dtStamp}\r\n");
        sb.Append($"DTSTART;TZID=Asia/Ho_Chi_Minh:{dtStart}\r\n");
        sb.Append($"DTEND;TZID=Asia/Ho_Chi_Minh:{dtEnd}\r\n");
        sb.Append($"SUMMARY:{summary}\r\n");
        sb.Append($"LOCATION:{location}\r\n");
        sb.Append($"DESCRIPTION:{description}\r\n");
        sb.Append("STATUS:CONFIRMED\r\n");
        sb.Append("BEGIN:VALARM\r\n");
        sb.Append("ACTION:DISPLAY\r\n");
        sb.Append($"DESCRIPTION:Nhắc lịch khám CareFlow ({Escape(bookingCode)}) sau 30 phút nữa\r\n");
        sb.Append("TRIGGER:-PT30M\r\n");
        sb.Append("END:VALARM\r\n");
        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    private static string Escape(string input) =>
        (input ?? "")
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n");
}
