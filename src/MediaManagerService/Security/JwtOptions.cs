namespace MediaManagerService.Security;

/// <summary>
/// Настройки валидации JWT (секция "Jwt"); должны совпадать с IdentityService.
/// SigningKey не хранится в репозитории: dev — appsettings.Development.json,
/// остальные среды — переменная окружения Jwt__SigningKey / секрет K8s.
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
