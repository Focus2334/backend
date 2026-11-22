using System.Security.Claims;

namespace MediaManagerService.Security;

public static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// Идентификатор пользователя из claim "sub" (JWT, MapInboundClaims = false).
    /// </summary>
    public static Guid GetUserId(this ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue("sub")
                    ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(value, out var userId)
            ? userId
            : throw new InvalidOperationException("Authenticated principal has no valid 'sub' claim.");
    }
}
