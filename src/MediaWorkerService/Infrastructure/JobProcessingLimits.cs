namespace MediaWorkerService.Infrastructure;

/// <summary>
/// Общие ограничения обработки задач (используются консьюмером и Cron-воркером).
/// MaxAttempts согласован с политикой Retry MassTransit: 1 первичная попытка + 3 повтора.
/// </summary>
public static class JobProcessingLimits
{
    /// <summary>Максимальное число попыток обработки одной задачи (включая первую).</summary>
    public const int MaxAttempts = 4;

    /// <summary>Интервал между повторными попытками (ТЗ п.5: 2 секунды).</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Интервалы Retry-политики MassTransit, выведенные из <see cref="MaxAttempts"/>,
    /// чтобы конфигурация брокера и логика консьюмера не разъезжались.
    /// </summary>
    public static readonly TimeSpan[] RetryIntervals =
        Enumerable.Repeat(RetryInterval, MaxAttempts - 1).ToArray();
}
