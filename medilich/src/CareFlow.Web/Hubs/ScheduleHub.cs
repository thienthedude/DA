using CareFlow.Application.Realtime;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.SignalR;

namespace CareFlow.Web.Hubs;

public sealed class ScheduleHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var actor = Context.User?.ToActorContext();
        if (actor is not null)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{actor.UserId}");
        }
        await base.OnConnectedAsync();
    }

    public Task JoinScheduleFeed() => Groups.AddToGroupAsync(Context.ConnectionId, "schedule-feed");
}

public sealed class SignalRRealtimeNotifier(IHubContext<ScheduleHub> hubContext) : IRealtimeNotifier
{
    public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default) =>
        hubContext.Clients.All.SendAsync("ScheduleChanged", evt, ct);

    public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default) =>
        hubContext.Clients.Group($"user:{evt.UserId}").SendAsync("UserNotification", evt, ct);

    public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default) =>
        hubContext.Clients.All.SendAsync("QueueChanged", evt, ct);
}
