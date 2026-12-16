using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using MediaManagerService.Statistics;
using Microsoft.EntityFrameworkCore;

namespace CloudMediaVortex.Tests;

public class JobStatsServiceTests
{
    private static JobsDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<JobsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static Job NewJob(
        Guid userId, JobStatus status, string format, DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SourceUrl = "https://example.com/a.mp4",
            TargetFormat = format,
            Status = status,
            Attempts = 1,
            CreatedAt = createdAt,
            LastUpdated = updatedAt
        };

    [Fact]
    public async Task GetStats_ComputesTotalsSuccessRateAndSlices()
    {
        var userId = Guid.NewGuid();
        var otherUser = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using var db = CreateDb();
        db.Jobs.AddRange(
            NewJob(userId, JobStatus.Completed, "webm", now.AddMinutes(-30), now.AddMinutes(-29)),
            NewJob(userId, JobStatus.Completed, "webm", now.AddMinutes(-20), now.AddMinutes(-18)),
            NewJob(userId, JobStatus.Failed, "mp4", now.AddMinutes(-10), now.AddMinutes(-9)),
            NewJob(userId, JobStatus.Pending, "mp4", now, now),
            NewJob(otherUser, JobStatus.Completed, "webm", now, now));
        await db.SaveChangesAsync();

        var service = new JobStatsService(db);
        var result = await service.GetStatsAsync(userId, null, null, StatsGroupBy.All, CancellationToken.None);

        Assert.Equal(4, result.Totals.Total);
        Assert.Equal(2, result.Totals.Completed);
        Assert.Equal(1, result.Totals.Failed);
        Assert.Equal(1, result.Totals.Pending);
        Assert.Equal(0, result.Totals.Processing);
        Assert.Equal(2d / 3d, result.SuccessRate, 3);
        Assert.NotNull(result.AvgProcessingSeconds);

        var webm = Assert.Single(result.ByFormat, f => f.TargetFormat == "webm");
        Assert.Equal(2, webm.Total);
        Assert.Equal(2, webm.Completed);

        var mp4 = Assert.Single(result.ByFormat, f => f.TargetFormat == "mp4");
        Assert.Equal(2, mp4.Total);
        Assert.Equal(1, mp4.Failed);

        Assert.NotEmpty(result.ByDay);
        Assert.NotNull(result.LastJobAt);
    }

    [Fact]
    public async Task GetStats_RespectsPeriodFilter()
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using var db = CreateDb();
        db.Jobs.AddRange(
            NewJob(userId, JobStatus.Completed, "webm", now.AddDays(-10), now.AddDays(-10)),
            NewJob(userId, JobStatus.Completed, "webm", now.AddDays(-1), now.AddDays(-1)));
        await db.SaveChangesAsync();

        var service = new JobStatsService(db);
        var result = await service.GetStatsAsync(
            userId, now.AddDays(-2), null, StatsGroupBy.All, CancellationToken.None);

        Assert.Equal(1, result.Totals.Total);
        Assert.Equal(1, result.Totals.Completed);
    }

    [Fact]
    public async Task GetStats_GroupByFormat_OmitsDaySlice()
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using var db = CreateDb();
        db.Jobs.Add(NewJob(userId, JobStatus.Completed, "webm", now, now));
        await db.SaveChangesAsync();

        var service = new JobStatsService(db);
        var result = await service.GetStatsAsync(userId, null, null, StatsGroupBy.Format, CancellationToken.None);

        Assert.NotEmpty(result.ByFormat);
        Assert.Empty(result.ByDay);
    }

    [Fact]
    public async Task GetStats_CountsCancelledInTotal()
    {
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using var db = CreateDb();
        db.Jobs.AddRange(
            NewJob(userId, JobStatus.Completed, "webm", now, now),
            NewJob(userId, JobStatus.Cancelled, "mp4", now, now));
        await db.SaveChangesAsync();

        var service = new JobStatsService(db);
        var result = await service.GetStatsAsync(userId, null, null, StatsGroupBy.All, CancellationToken.None);

        Assert.Equal(2, result.Totals.Total);
        Assert.Equal(1, result.Totals.Completed);
        Assert.Equal(1, result.Totals.Cancelled);
    }
}
