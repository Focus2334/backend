using System.Security.Claims;
using MediaManagerService.Security;

namespace CloudMediaVortex.Tests;

public class ClaimsPrincipalExtensionsTests
{
    [Fact]
    public void GetUserId_ReturnsSubClaim()
    {
        var id = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())]));

        Assert.Equal(id, principal.GetUserId());
    }

    [Fact]
    public void GetUserId_Throws_WhenClaimMissing()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());

        Assert.Throws<InvalidOperationException>(() => principal.GetUserId());
    }

    [Fact]
    public void GetUserId_Throws_WhenClaimIsNotGuid()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "not-a-guid")]));

        Assert.Throws<InvalidOperationException>(() => principal.GetUserId());
    }
}
