using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace CloudMediaVortex.IntegrationTests.Infrastructure;

/// <summary>
/// Общие параметры JWT для интеграционных тестов и фабрика токена
/// (тем же ключом подписывает IdentityService и валидирует MediaManagerService).
/// </summary>
internal static class TestAuth
{
    public const string Issuer = "CloudMediaVortex.Identity";
    public const string Audience = "CloudMediaVortex";

    public static readonly string SigningKey = new('k', 48);

    public static string CreateToken(Guid? userId = null)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", (userId ?? Guid.NewGuid()).ToString()),
            new Claim("email", "test@example.com"),
            new Claim("role", "User"),
            new Claim("jti", Guid.NewGuid().ToString())
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
