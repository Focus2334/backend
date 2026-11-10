namespace MediaManagerService.Infrastructure;

/// <summary>
/// Справочник поддерживаемых форматов конвертации (ТЗ: валидация входящих параметров).
/// </summary>
public static class MediaFormats
{
    public static readonly IReadOnlySet<string> Supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "webm", "mkv", "avi", "mov",
        "mp3", "wav", "flac", "ogg",
        "jpg", "jpeg", "png", "webp"
    };

    public static bool IsSupported(string targetFormat) =>
        Supported.Contains(targetFormat);
}
