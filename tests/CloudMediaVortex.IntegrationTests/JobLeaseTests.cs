using CloudMediaVortex.IntegrationTests.Infrastructure;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace CloudMediaVortex.IntegrationTests;

/// <summary>
/// Проверка lease-механизма (ТЗ: идемпотентность и распределённая блокировка) на реальном
/// PostgreSQL: атомарный перевод Pending → Processing срабатывает ровно один раз.
/// </summary>
[Collection(IntegrationCollection.Name)]
public class JobLeaseTests(InfrastructureFixture infra)
{
    [DockerFact]
    public async Task Lease_IsTakenOnlyOnce()
    {
        var options = new DbContextOptionsBuilder<JobsDbContext>()
            .UseNpgsql(infra.PostgresConnectionString)
            .Options;

        await using var db = new JobsDbContext(options);
        await db.Database.MigrateAsync();

        var jobId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.Jobs.Add(new Job
        {
            Id = jobId,
            UserId = Guid.NewGuid(),
            SourceUrl = "https://example.com/a.mp4",
            TargetFormat = "webm",
            Status = JobStatus.Pending,
            Attempts = 0,
            CreatedAt = now,
            LastUpdated = now
        });
        await db.SaveChangesAsync();

        var first = await LeaseAsync(db, jobId);
        var second = await LeaseAsync(db, jobId);

        Assert.Equal(1, first);
        Assert.Equal(0, second);

        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Processing, job.Status);
        Assert.Equal(1, job.Attempts);
    }

    private static Task<int> LeaseAsync(JobsDbContext db, Guid jobId) =>
        db.Jobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Processing)
                .SetProperty(j => j.LastUpdated, DateTimeOffset.UtcNow)
                .SetProperty(j => j.Attempts, j => j.Attempts + 1));
}
