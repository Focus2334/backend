using System.ComponentModel.DataAnnotations;

namespace MediaManagerService.Api;

/// <summary>Запрос на создание задачи конвертации.</summary>
public record CreateJobRequest(
    [property: Required, MaxLength(2048)] string SourceUrl,
    [property: Required, MaxLength(20)] string TargetFormat);

/// <summary>Запрос на частичное обновление задачи (PATCH /api/jobs/{id}).</summary>
public record UpdateJobRequest(
    [property: MaxLength(20)] string? TargetFormat,
    bool? Cancel);

/// <summary>Ответ с состоянием задачи.</summary>
public record JobResponse(
    Guid Id,
    Guid UserId,
    string Status,
    string SourceUrl,
    string TargetFormat,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUpdated,
    /// <summary>Относительная ссылка на скачивание результата (только для Completed).</summary>
    string? DownloadUrl);

/// <summary>Сообщение для SignalR-клиентов о смене статуса.</summary>
public record JobStatusChanged(Guid JobId, string Status, string? Message);

/// <summary>Распределение задач по статусам.</summary>
public record JobStatsTotals(int Total, int Pending, int Processing, int Completed, int Failed, int Cancelled);

/// <summary>Срез статистики по целевому формату.</summary>
public record JobStatsByFormat(string TargetFormat, int Total, int Completed, int Failed);

/// <summary>Срез статистики по дням (для графика).</summary>
public record JobStatsByDay(DateOnly Date, int Created, int Completed, int Failed);

/// <summary>
/// Агрегированная статистика конвертаций пользователя (Этап 6).
/// </summary>
public record JobStatsResponse(
    JobStatsTotals Totals,
    double SuccessRate,
    double? AvgProcessingSeconds,
    IReadOnlyList<JobStatsByFormat> ByFormat,
    IReadOnlyList<JobStatsByDay> ByDay,
    DateTimeOffset? LastJobAt,
    DateTimeOffset? From,
    DateTimeOffset? To);
