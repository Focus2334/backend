using MediaManagerService.Api;
using MediaManagerService.Infrastructure;
using MediaManagerService.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace MediaManagerService.Statistics;

/// <summary>Выбор срезов статистики (?groupBy=all|day|format).</summary>
public enum StatsGroupBy
{
    All,
    Day,
    Format
}

/// <summary>
/// Агрегация статистики конвертаций пользователя (Этап 6).
/// Считается только по задачам переданного пользователя; тяжёлые срезы
/// агрегируются на стороне БД через GroupBy/Count.
/// </summary>
public sealed class JobStatsService(JobsDbContext db)
{
    private const int DefaultWindowDays = 30;

    public async Task<JobStatsResponse> GetStatsAsync(
        Guid userId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        StatsGroupBy groupBy,
        CancellationToken ct)
    {
        var query = db.Jobs.AsNoTracking().Where(j => j.UserId == userId);

        if (from is not null)
        {
            query = query.Where(j => j.CreatedAt >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(j => j.CreatedAt <= to.Value);
        }

        // Сводка по статусам — агрегация на стороне БД.
        var statusCounts = await query
            .GroupBy(j => j.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Count(JobStatus status) => statusCounts.FirstOrDefault(x => x.Status == status)?.Count ?? 0;

        var pending = Count(JobStatus.Pending);
        var processing = Count(JobStatus.Processing);
        var completed = Count(JobStatus.Completed);
        var failed = Count(JobStatus.Failed);
        var cancelled = Count(JobStatus.Cancelled);
        var total = pending + processing + completed + failed + cancelled;

        var finished = completed + failed;
        var successRate = finished == 0 ? 0d : Math.Round((double)completed / finished, 4);

        // Срез по форматам — GroupBy на стороне БД.
        IReadOnlyList<JobStatsByFormat> byFormat = [];
        if (groupBy is StatsGroupBy.All or StatsGroupBy.Format)
        {
            var formatRows = await query
                .GroupBy(j => j.TargetFormat)
                .Select(g => new
                {
                    TargetFormat = g.Key,
                    Total = g.Count(),
                    Completed = g.Count(j => j.Status == JobStatus.Completed),
                    Failed = g.Count(j => j.Status == JobStatus.Failed)
                })
                .ToListAsync(ct);

            byFormat = formatRows
                .OrderByDescending(r => r.Total)
                .ThenBy(r => r.TargetFormat, StringComparer.Ordinal)
                .Select(r => new JobStatsByFormat(r.TargetFormat, r.Total, r.Completed, r.Failed))
                .ToList();
        }

        // Срез по дням — группировка по дате на стороне БД, окно по умолчанию — последние 30 дней.
        IReadOnlyList<JobStatsByDay> byDay = [];
        if (groupBy is StatsGroupBy.All or StatsGroupBy.Day)
        {
            var dayRows = await query
                .GroupBy(j => j.CreatedAt.Date)
                .Select(g => new
                {
                    Day = g.Key,
                    Created = g.Count(),
                    Completed = g.Count(j => j.Status == JobStatus.Completed),
                    Failed = g.Count(j => j.Status == JobStatus.Failed)
                })
                .ToListAsync(ct);

            var windowStart = (from ?? DateTimeOffset.UtcNow.AddDays(-(DefaultWindowDays - 1))).UtcDateTime.Date;
            var windowEnd = (to ?? DateTimeOffset.UtcNow).UtcDateTime.Date;

            byDay = dayRows
                .Where(r => r.Day >= windowStart && r.Day <= windowEnd)
                .OrderBy(r => r.Day)
                .Select(r => new JobStatsByDay(
                    DateOnly.FromDateTime(r.Day), r.Created, r.Completed, r.Failed))
                .ToList();
        }

        // Среднее время обработки (lastUpdated − createdAt) по завершённым задачам.
        var completedTimes = await query
            .Where(j => j.Status == JobStatus.Completed)
            .Select(j => new { j.CreatedAt, j.LastUpdated })
            .ToListAsync(ct);

        double? avgProcessingSeconds = completedTimes.Count == 0
            ? null
            : Math.Round(completedTimes.Average(j => (j.LastUpdated - j.CreatedAt).TotalSeconds), 3);

        // Время последней задачи — MAX на стороне БД.
        var lastJobAt = await query
            .Select(j => (DateTimeOffset?)j.CreatedAt)
            .MaxAsync(ct);

        return new JobStatsResponse(
            new JobStatsTotals(total, pending, processing, completed, failed, cancelled),
            successRate,
            avgProcessingSeconds,
            byFormat,
            byDay,
            lastJobAt,
            from,
            to);
    }
}
