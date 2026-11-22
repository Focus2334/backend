namespace IdentityService.Security;

/// <summary>
/// Настройки выпуска/валидации JWT (секция "Jwt").
/// SigningKey не хранится в репозитории: в dev — appsettings.Development.json,
/// в остальных средах — переменная окружения Jwt__SigningKey / секрет K8s.
/// </summary>
public class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "CloudMediaVortex.Identity";
    public string Audience { get; set; } = "CloudMediaVortex";

    /// <summary>Симметричный ключ HS256, минимум 32 байта.</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int ExpiryMinutes { get; set; } = 60;
}
