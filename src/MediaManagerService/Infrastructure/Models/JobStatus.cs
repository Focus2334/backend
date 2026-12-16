namespace MediaManagerService.Infrastructure.Models;

public enum JobStatus
{
    Pending,
    Processing,
    Completed,
    Failed,

    /// <summary>Задача отменена пользователем до начала обработки.</summary>
    Cancelled
}
