using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CloudMediaVortex.IntegrationTests.Infrastructure;
using MediaManagerService.Infrastructure;

namespace CloudMediaVortex.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class JobsApiTests(InfrastructureFixture infra)
{
    [DockerFact]
    public async Task CreateJob_WithoutToken_Returns401()
    {
        using var app = TestAppFactory.Create<JobsDbContext>(infra);
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/jobs", new { sourceUrl = "https://example.com/a.mp4", targetFormat = "webm" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DockerFact]
    public async Task CreateJob_UnsupportedFormat_Returns400()
    {
        using var app = TestAppFactory.Create<JobsDbContext>(infra);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestAuth.CreateToken());

        var response = await client.PostAsJsonAsync(
            "/api/jobs", new { sourceUrl = "https://example.com/a.mp4", targetFormat = "exe" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [DockerFact]
    public async Task CreateJob_Then_Get_ReturnsPending()
    {
        using var app = TestAppFactory.Create<JobsDbContext>(infra);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestAuth.CreateToken());

        var create = await client.PostAsJsonAsync(
            "/api/jobs", new { sourceUrl = "https://example.com/a.mp4", targetFormat = "webm" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var createDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var jobId = createDoc.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("Pending", createDoc.RootElement.GetProperty("status").GetString());

        var get = await client.GetAsync($"/api/jobs/{jobId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
    }

    [DockerFact]
    public async Task GetJob_Unknown_Returns404()
    {
        using var app = TestAppFactory.Create<JobsDbContext>(infra);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestAuth.CreateToken());

        var response = await client.GetAsync($"/api/jobs/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
