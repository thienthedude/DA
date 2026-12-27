namespace CareFlow.Domain;

public sealed record PolicyDecision(bool Allowed, string? ErrorMessage = null)
{
    public static readonly PolicyDecision Ok = new(true);
    public static PolicyDecision Deny(string message) => new(false, message);
}

public static class BookingPolicy
{
    public static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);
    public static readonly TimeSpan PatientCutoffBeforeStart = TimeSpan.FromHours(2);

    public static DateTime ToVietnamNow(DateTimeOffset utcNow) =>
        DateTime.SpecifyKind(utcNow.ToOffset(VietnamUtcOffset).DateTime, DateTimeKind.Unspecified);

    public static DateTime ToVietnamTime(DateTime utcDateTime) =>
        DateTime.SpecifyKind(DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc).Add(VietnamUtcOffset), DateTimeKind.Unspecified);

    public static string FormatRelativeWindow(DateTime startVietnam, DateTime endVietnam, DateTime nowVietnam)
    {
        if (nowVietnam >= startVietnam && nowVietnam < endVietnam) return "Đang trong giờ khám";
        if (nowVietnam >= endVietnam)
        {
            var elapsed = nowVietnam - endVietnam;
            if (elapsed.TotalMinutes < 60) return $"Đã kết thúc {(int)elapsed.TotalMinutes} phút trước";
            if (elapsed.TotalHours < 24) return $"Đã kết thúc {(int)elapsed.TotalHours} giờ trước";
            return $"Đã kết thúc {(int)elapsed.TotalDays} ngày trước";
        }

        var remaining = startVietnam - nowVietnam;
        if (remaining.TotalMinutes < 60) return $"Còn {(int)Math.Ceiling(remaining.TotalMinutes)} phút nữa";
        if (remaining.TotalHours < 24) return $"Còn {(int)remaining.TotalHours} giờ {remaining.Minutes} phút nữa";
        return $"Còn {(int)remaining.TotalDays} ngày {remaining.Hours} giờ nữa";
    }

    public static bool HasOverlap(DateTime startA, DateTime endA, DateTime startB, DateTime endB) =>
        startA < endB && startB < endA;

    public static bool IsValidShift(DateTime start, DateTime end, int durationMinutes)
    {
        if (end <= start || DateOnly.FromDateTime(start) != DateOnly.FromDateTime(end)) return false;
        var totalMinutes = (end - start).TotalMinutes;
        return durationMinutes >= 5 && durationMinutes <= totalMinutes;
    }

    public static bool IsValidSlotOnShift(Shift shift, DateTime slotStart, DateTime slotEnd)
    {
        if (!IsValidShift(shift.Start, shift.End, shift.DurationMinutes)) return false;
        if (slotStart < shift.Start || slotEnd > shift.End || slotEnd <= slotStart) return false;

        long expectedSeconds = shift.DurationMinutes * 60L;
        long actualSeconds = (long)(slotEnd - slotStart).TotalSeconds;
        long offsetSeconds = (long)(slotStart - shift.Start).TotalSeconds;

        return (slotEnd - slotStart).Ticks == TimeSpan.FromMinutes(shift.DurationMinutes).Ticks
            && actualSeconds == expectedSeconds
            && offsetSeconds >= 0
            && offsetSeconds % expectedSeconds == 0;
    }

    public static bool IsActiveBookingStatus(VisitStatus status) =>
        status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress;

    public static PolicyDecision CanPatientCancelOrReschedule(VisitStatus status, DateTime visitStart, DateTime nowVietnam)
    {
        if (status == VisitStatus.Cancelled)
            return PolicyDecision.Deny("Lịch hẹn này đã bị hủy trước đó.");
        if (status is VisitStatus.InProgress or VisitStatus.Completed)
            return PolicyDecision.Deny("Lịch khám đang diễn ra hoặc đã hoàn tất, không thể hủy hay đổi lịch.");
        if (status == VisitStatus.NoShow)
            return PolicyDecision.Deny("Lịch hẹn đã được ghi nhận vắng mặt.");
        if (visitStart <= nowVietnam)
            return PolicyDecision.Deny("Không thể thay đổi hoặc hủy lịch hẹn đã đến hoặc đã qua giờ khám.");
        if (visitStart - nowVietnam < PatientCutoffBeforeStart)
            return PolicyDecision.Deny("Bệnh nhân chỉ có thể đổi hoặc hủy lịch trước giờ khám tối thiểu 2 tiếng. Vui lòng liên hệ cơ sở y tế để được hỗ trợ.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanCancel(UserRole actorRole, VisitStatus status, DateTime visitStart, DateTime nowVietnam)
    {
        if (status == VisitStatus.Cancelled)
            return PolicyDecision.Deny("Lịch hẹn này đã ở trạng thái Đã hủy.");
        if (status is VisitStatus.InProgress or VisitStatus.Completed)
            return PolicyDecision.Deny("Lịch khám đang diễn ra hoặc đã hoàn tất, không thể hủy.");
        if (status == VisitStatus.NoShow)
            return PolicyDecision.Deny("Lịch hẹn đã được ghi nhận vắng mặt, không thể hủy.");
        return actorRole == UserRole.Patient
            ? CanPatientCancelOrReschedule(status, visitStart, nowVietnam)
            : PolicyDecision.Ok;
    }

    public static PolicyDecision CanReschedule(UserRole actorRole, VisitStatus status, DateTime visitStart, DateTime nowVietnam)
    {
        if (status == VisitStatus.Cancelled)
            return PolicyDecision.Deny("Không thể đổi lịch hẹn đã bị hủy.");
        if (status is VisitStatus.InProgress or VisitStatus.Completed)
            return PolicyDecision.Deny("Lịch khám đang diễn ra hoặc đã hoàn tất, không thể đổi lịch.");
        if (status == VisitStatus.NoShow)
            return PolicyDecision.Deny("Lịch hẹn đã được ghi nhận vắng mặt, không thể đổi lịch.");
        if (actorRole == UserRole.Patient)
            return CanPatientCancelOrReschedule(status, visitStart, nowVietnam);
        if (visitStart < nowVietnam)
            return PolicyDecision.Deny("Không thể đổi lịch hẹn đã quá giờ khám.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanConfirm(UserRole actorRole, VisitStatus status, DateTime visitStart, DateTime nowVietnam)
    {
        if (actorRole == UserRole.Patient)
            return PolicyDecision.Deny("Bệnh nhân không có quyền xác nhận lịch khám.");
        if (status != VisitStatus.Pending)
            return PolicyDecision.Deny("Chỉ có thể xác nhận lịch hẹn đang ở trạng thái Chờ xác nhận.");
        if (visitStart < nowVietnam)
            return PolicyDecision.Deny("Không thể xác nhận lịch hẹn đã quá giờ khám.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanCallIntoRoom(
        UserRole actorRole,
        VisitStatus status,
        bool isCheckedIn,
        bool roomAlreadyHasInProgress)
    {
        if (actorRole is not (UserRole.Doctor or UserRole.Admin))
            return PolicyDecision.Deny("Chỉ bác sĩ hoặc quản trị viên mới có quyền gọi bệnh nhân vào phòng khám.");
        if (status == VisitStatus.InProgress)
            return PolicyDecision.Deny("Bệnh nhân này hiện đã ở trong phòng khám.");
        if (status is VisitStatus.Completed or VisitStatus.Cancelled or VisitStatus.NoShow)
            return PolicyDecision.Deny("Lịch khám đã kết thúc hoặc bị hủy, không thể gọi vào phòng.");
        if (status is not (VisitStatus.Confirmed or VisitStatus.Pending))
            return PolicyDecision.Deny("Trạng thái lịch khám không hợp lệ để gọi vào phòng.");
        if (!isCheckedIn)
            return PolicyDecision.Deny("Bệnh nhân chưa làm thủ tục tiếp đón tại quầy, chưa thể gọi vào phòng khám.");
        if (roomAlreadyHasInProgress)
            return PolicyDecision.Deny("Phòng khám đang có bệnh nhân đang khám. Vui lòng hoàn tất ca hiện tại trước khi gọi số tiếp theo.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanCompleteVisit(UserRole actorRole, VisitStatus status, bool isCheckedIn)
    {
        if (actorRole is not (UserRole.Doctor or UserRole.Admin))
            return PolicyDecision.Deny("Chỉ bác sĩ hoặc quản trị viên mới có quyền hoàn tất ca khám.");
        if (status == VisitStatus.Completed)
            return PolicyDecision.Deny("Ca khám này đã được hoàn tất trước đó.");
        if (status is VisitStatus.Cancelled or VisitStatus.NoShow)
            return PolicyDecision.Deny("Không thể hoàn tất lịch khám đã hủy hoặc vắng mặt.");
        if (status == VisitStatus.InProgress)
            return PolicyDecision.Ok;
        if (isCheckedIn && status is VisitStatus.Confirmed or VisitStatus.Pending)
            return PolicyDecision.Ok;
        return PolicyDecision.Deny("Cần tiếp đón hoặc gọi bệnh nhân vào phòng trước khi hoàn tất ca khám.");
    }

    public static PolicyDecision CanEditClinicalSummary(UserRole actorRole, VisitStatus status)
    {
        if (actorRole is not (UserRole.Doctor or UserRole.Admin))
            return PolicyDecision.Deny("Chỉ bác sĩ hoặc quản trị viên mới có quyền cập nhật kết quả khám.");
        if (status != VisitStatus.Completed)
            return PolicyDecision.Deny("Chỉ có thể cập nhật kết quả khám cho lịch hẹn đã hoàn tất.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanMarkNoShow(UserRole actorRole, VisitStatus status)
    {
        if (actorRole is not (UserRole.Doctor or UserRole.Admin or UserRole.Receptionist))
            return PolicyDecision.Deny("Bạn không có quyền ghi nhận bệnh nhân vắng mặt.");
        if (status == VisitStatus.NoShow)
            return PolicyDecision.Deny("Lịch hẹn này đã được ghi nhận vắng mặt trước đó.");
        if (status == VisitStatus.Completed)
            return PolicyDecision.Deny("Không thể ghi nhận vắng mặt cho lịch khám đã hoàn tất.");
        if (status == VisitStatus.Cancelled)
            return PolicyDecision.Deny("Không thể ghi nhận vắng mặt cho lịch khám đã hủy.");
        if (!IsActiveBookingStatus(status))
            return PolicyDecision.Deny("Trạng thái lịch khám không hợp lệ để ghi nhận vắng mặt.");
        return PolicyDecision.Ok;
    }

    public static PolicyDecision CanSubmitFeedback(VisitStatus status, bool isCheckedIn)
    {
        if (status == VisitStatus.Cancelled)
            return PolicyDecision.Deny("Không thể gửi đánh giá cho lịch hẹn đã hủy.");
        if (status == VisitStatus.NoShow)
            return PolicyDecision.Deny("Không thể gửi đánh giá cho lịch hẹn đã ghi nhận vắng mặt.");
        if (status == VisitStatus.Completed || isCheckedIn)
            return PolicyDecision.Ok;
        return PolicyDecision.Deny("Chỉ có thể gửi đánh giá sau khi đã tiếp đón hoặc hoàn tất buổi khám.");
    }

    public static PolicyDecision CanDeleteShift(IReadOnlyList<Visit> visitsInShift)
    {
        var activeCount = visitsInShift.Count(v =>
            v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress or VisitStatus.Completed);
        return activeCount > 0
            ? PolicyDecision.Deny($"Không thể xóa ca làm việc vì đang có {activeCount} lịch khám đang hoạt động hoặc đã hoàn tất.")
            : PolicyDecision.Ok;
    }

    public static PolicyDecision CanUpdateShift(Shift updatedShift, IReadOnlyList<Visit> visitsInShift)
    {
        if (!IsValidShift(updatedShift.Start, updatedShift.End, updatedShift.DurationMinutes))
            return PolicyDecision.Deny("Ca làm việc phải bắt đầu và kết thúc trong cùng một ngày, thời lượng khám tối thiểu 5 phút và không vượt quá tổng độ dài ca.");

        var impacted = visitsInShift
            .Where(v => IsActiveBookingStatus(v.Status))
            .Count(v => !IsValidSlotOnShift(updatedShift, v.Start, v.End));

        return impacted > 0
            ? PolicyDecision.Deny($"Không thể cập nhật ca làm việc vì sẽ ảnh hưởng tới {impacted} lịch hẹn đang giữ chỗ.")
            : PolicyDecision.Ok;
    }
}
