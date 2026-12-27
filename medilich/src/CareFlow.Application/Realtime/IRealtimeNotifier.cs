namespace CareFlow.Application.Realtime;

public sealed record ScheduleChangedEvent(
    string EventType,
    int? DoctorId,
    string? DayIso,
    string? BookingCode,
    string ActorName,
    string ActorRole,
    string Summary,
    DateTime OccurredAtVietnam,
    long ServerUtcMs);

public sealed record UserNotificationEvent(
    int NotificationId,
    int UserId,
    string Title,
    string Body,
    string? LinkUrl,
    string Category,
    DateTime OccurredAtVietnam);

public sealed record QueueChangedEvent(
    string ClinicRoom,
    string DoctorName,
    string BookingCode,
    int QueueNumber,
    string MaskedPatientName,
    DateTime OccurredAtVietnam,
    string EventType = "CHECKED_IN");

public interface IRealtimeNotifier
{
    Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default);
    Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default);
    Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default);
}

public sealed class NullRealtimeNotifier : IRealtimeNotifier
{
    public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default) =>
        Task.CompletedTask;
}
