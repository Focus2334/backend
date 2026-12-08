namespace MediaManagerService.Infrastructure;

/// <summary>
/// Настройки доступа к файлам (секция "Storage" в appsettings.json).
/// Manager отдаёт результаты по GET /api/jobs/{id}/result и принимает загруженные
/// файлы; и то и другое лежит в каталогах, общих с воркером (docker volumes
/// worker-output и uploads).
/// </summary>
public class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Каталог с результатами конвертации (в production — volume worker-output, /data/output).</summary>
    public string OutputDirectory { get; set; } = "output";

    /// <summary>Каталог для загруженных пользователем файлов (в production — volume uploads, /data/uploads).</summary>
    public string UploadsDirectory { get; set; } = "uploads";

    /// <summary>Максимальный размер загружаемого файла в байтах.</summary>
    public long MaxUploadBytes { get; set; } = 512L * 1024 * 1024;
}
