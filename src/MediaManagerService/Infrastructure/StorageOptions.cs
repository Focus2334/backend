namespace MediaManagerService.Infrastructure;

/// <summary>
/// Настройки доступа к результатам конвертации (секция "Storage" в appsettings.json).
/// Manager отдаёт готовые файлы по GET /api/jobs/{id}/result и читает их из того же
/// каталога, куда пишет воркер (Ffmpeg:OutputDirectory). В production это общий
/// docker volume worker-output, смонтированный в /data/output.
/// </summary>
public class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Каталог с результатами конвертации.</summary>
    public string OutputDirectory { get; set; } = "output";
}
