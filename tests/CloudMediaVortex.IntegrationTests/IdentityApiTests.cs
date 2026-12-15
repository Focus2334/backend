using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CloudMediaVortex.IntegrationTests.Infrastructure;
using IdentityService.Security;

namespace CloudMediaVortex.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class IdentityApiTests(InfrastructureFixture infra)
{
    [DockerFact]
    public async Task Register_Login_And_Me_Flow()
    {
        using var app = TestAppFactory.Create<JwtTokenService>(infra);
        using var client = app.CreateClient();

        var email = $"user-{Guid.NewGuid():N}@example.com";

        var register = await client.PostAsJsonAsync(
            "/api/auth/register", new { email, password = "StrongPass123" });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);

        using var registerDoc = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        var accessToken = registerDoc.RootElement.GetProperty("accessToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(accessToken));

        var login = await client.PostAsJsonAsync(
            "/api/auth/login", new { email, password = "StrongPass123" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        using var meDoc = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.Equal(email, meDoc.RootElement.GetProperty("email").GetString());
    }

    [DockerFact]
    public async Task Register_DuplicateEmail_Returns409()
    {
        using var app = TestAppFactory.Create<JwtTokenService>(infra);
        using var client = app.CreateClient();

        var email = $"dup-{Guid.NewGuid():N}@example.com";
        await client.PostAsJsonAsync("/api/auth/register", new { email, password = "StrongPass123" });

        var second = await client.PostAsJsonAsync(
            "/api/auth/register", new { email, password = "StrongPass123" });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [DockerFact]
    public async Task Register_InvalidInput_Returns400()
    {
        using var app = TestAppFactory.Create<JwtTokenService>(infra);
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/register", new { email = "not-an-email", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [DockerFact]
    public async Task Me_WithoutToken_Returns401()
    {
        using var app = TestAppFactory.Create<JwtTokenService>(infra);
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
