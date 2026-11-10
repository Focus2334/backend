using Microsoft.AspNetCore.SignalR;

namespace MediaManagerService.Hubs;

/// <summary>
/// SignalR Hub для real-time уведомлений об изменении статусов задач.
/// Клиенты подписываются на конкретную задачу методом SubscribeToJob.
/// </summary>
public class JobsHub : Hub
{
    public Task SubscribeToJob(string jobId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, GroupName(jobId));

    public Task UnsubscribeFromJob(string jobId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(jobId));

    public static string GroupName(string jobId) => $"job-{jobId}";
}
