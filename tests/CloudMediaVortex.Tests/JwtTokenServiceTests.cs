using System.IdentityModel.Tokens.Jwt;
using IdentityService.Infrastructure.Models;
using IdentityService.Security;
using Microsoft.Extensions.Options;

namespace CloudMediaVortex.Tests;

public class JwtTokenServiceTests
{
    private static JwtTokenService CreateService(string signingKey) =>
        new(Options.Create(new JwtOptions
        {
            Issuer = "test-issuer",
            Audience = "test-audience",
            SigningKey = signingKey,
            ExpiryMinutes = 30
        }));

    [Fact]
    public void CreateToken_ContainsExpectedClaims()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "user@example.com",
            Role = "User"
        };

        var result = CreateService(new string('k', 48)).CreateToken(user);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(result.AccessToken);

        Assert.Equal(user.Id.ToString(), token.Claims.Single(c => c.Type == "sub").Value);
        Assert.Equal(user.Email, token.Claims.Single(c => c.Type == "email").Value);
        Assert.Equal("User", token.Claims.Single(c => c.Type == "role").Value);
        Assert.Equal("test-issuer", token.Issuer);
        Assert.Equal("test-audience", token.Audiences.Single());
        Assert.True(result.ExpiresAt > DateTimeOffset.UtcNow);
        Assert.True(token.ValidTo > DateTime.UtcNow);
    }

    [Fact]
    public void CreateToken_TooShortSigningKey_Throws()
    {
        var service = CreateService("short-key");
        var user = new User { Id = Guid.NewGuid(), Email = "user@example.com", Role = "User" };

        Assert.Throws<InvalidOperationException>(() => service.CreateToken(user));
    }
}
