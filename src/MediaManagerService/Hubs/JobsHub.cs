using CloudMediaVortex.Telemetry;
using MediaManagerService.Infrastructure;
using MediaManagerService.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Hubs;

/// <summary>
/// SignalR Hub для real-time уведомлений об изменении статусов задач.
/// Требует JWT (для WebSocket — query string access_token) и разрешает
/// подписку только на задачи текущего пользователя.
/// </summary>
[Authorize]
public class JobsHub(JobsDbContext db) : Hub
{
    public async Task SubscribeToJob(string jobId)
    {
        using var activity = SignalRTelemetry.Source.StartActivity("signalr.subscribe");
        activity?.SetTag("job.id", jobId);

        if (!Guid.TryParse(jobId, out var id))
        {
            throw new HubException("Invalid job id.");
        }

        var principal = Context.User ?? throw new HubException("Authentication required.");
        var userId = principal.GetUserId();
        activity?.SetTag("user.id", userId);

        var ownsJob = await db.Jobs
            .AsNoTracking()
            .AnyAsync(j => j.Id == id && j.UserId == userId, Context.ConnectionAborted);

        if (!ownsJob)
        {
            // Не раскрываем существование чужих задач.
            throw new HubException("Job not found.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(jobId));
    }

    public async Task UnsubscribeFromJob(string jobId)
    {
        using var activity = SignalRTelemetry.Source.StartActivity("signalr.unsubscribe");
        activity?.SetTag("job.id", jobId);

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(jobId));
    }

    public static string GroupName(string jobId) => $"job-{jobId}";
}
