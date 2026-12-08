namespace Contracts;

/// <summary>
/// Команда на обработку медиафайла. Публикуется MediaManagerService,
/// потребляется MediaWorkerService.
/// </summary>
public interface ProcessMediaCommand
{
    Guid JobId { get; }
    string CorrelationId { get; }
    string SourceUrl { get; }

    /// <summary>
    /// Локальный путь к загруженному пользователем файлу. Если задан — воркер
    /// использует его как вход вместо SourceUrl (ffmpeg читает файл с диска).
    /// </summary>
    string? SourcePath { get; }

    string TargetFormat { get; }
}

/// <summary>
/// Событие успешного завершения обработки. Публикуется MediaWorkerService,
/// потребляется MediaManagerService.
/// </summary>
public interface JobCompletedEvent
{
    Guid JobId { get; }
    string CorrelationId { get; }
    string ResultUrl { get; }
    DateTimeOffset CompletedAt { get; }
}

/// <summary>
/// Событие неудачного завершения обработки. Публикуется MediaWorkerService,
/// потребляется MediaManagerService.
/// </summary>
public interface JobFailedEvent
{
    Guid JobId { get; }
    string CorrelationId { get; }
    string Reason { get; }
    DateTimeOffset FailedAt { get; }
}
