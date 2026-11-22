namespace MediaWorkerService.MediaProcessing;

/// <summary>
/// Настройки ffmpeg-обработки (секция "Ffmpeg" в appsettings.json).
/// </summary>
public class FfmpegOptions
{
    public const string SectionName = "Ffmpeg";

    /// <summary>
    /// false — вместо реального ffmpeg используется имитация работы (Task.Delay).
    /// Удобно для локальной разработки без установленного ffmpeg.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Путь до бинарника ffmpeg (имя из PATH или полный путь).
    /// </summary>
    public string BinaryPath { get; set; } = "ffmpeg";

    /// <summary>
    /// Каталог для результатов конвертации.
    /// </summary>
    public string OutputDirectory { get; set; } = "output";

    /// <summary>
    /// Таймаут одного ffmpeg-процесса. Обязан быть меньше порога Cron-воркера (10 мин),
    /// иначе задача может быть сброшена в Pending параллельно с работающим процессом.
    /// </summary>
    public int TimeoutMinutes { get; set; } = 8;
}
