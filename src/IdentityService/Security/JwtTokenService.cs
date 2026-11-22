using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using IdentityService.Infrastructure.Models;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace IdentityService.Security;

public record TokenResult(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Выпуск JWT (HS256) с claim'ами userId (sub), email, role, jti (ТЗ, п.7).
/// </summary>
public class JwtTokenService(IOptions<JwtOptions> options)
{
    private const int MinimumKeyBytes = 32;

    public TokenResult CreateToken(User user)
    {
        var opts = options.Value;

        if (string.IsNullOrWhiteSpace(opts.SigningKey) ||
            Encoding.UTF8.GetByteCount(opts.SigningKey) < MinimumKeyBytes)
        {
            throw new InvalidOperationException(
                $"Jwt:SigningKey must be configured and be at least {MinimumKeyBytes} bytes.");
        }

        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddMinutes(opts.ExpiryMinutes);

        var claims = new[]
        {
            new Claim("sub", user.Id.ToString()),
            new Claim("email", user.Email),
            new Claim("role", user.Role),
            new Claim("jti", Guid.NewGuid().ToString())
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(opts.SigningKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: opts.Issuer,
            audience: opts.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return new TokenResult(new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
