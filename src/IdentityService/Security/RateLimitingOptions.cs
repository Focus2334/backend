namespace IdentityService.Security;

/// <summary>
/// Настройки rate limiting для эндпоинтов аутентификации (секция "RateLimiting:Auth").
/// Ограничивает число попыток register/login в единицу времени на IP.
/// </summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting:Auth";

    /// <summary>Число разрешённых запросов в окно.</summary>
    public int PermitLimit { get; set; } = 10;

    /// <summary>Размер окна в секундах.</summary>
    public int WindowSeconds { get; set; } = 60;
}
