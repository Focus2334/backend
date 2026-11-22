using System.ComponentModel.DataAnnotations;

namespace MediaManagerService.Api;

/// <summary>Запрос на создание задачи конвертации.</summary>
public record CreateJobRequest(
    [property: Required, MaxLength(2048)] string SourceUrl,
    [property: Required, MaxLength(20)] string TargetFormat);

/// <summary>Ответ с состоянием задачи.</summary>
public record JobResponse(
    Guid Id,
    Guid UserId,
    string Status,
    string SourceUrl,
    string TargetFormat,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUpdated);

/// <summary>Сообщение для SignalR-клиентов о смене статуса.</summary>
public record JobStatusChanged(Guid JobId, string Status, string? Message);
