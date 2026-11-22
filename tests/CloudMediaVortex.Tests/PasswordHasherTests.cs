using IdentityService.Security;

namespace CloudMediaVortex.Tests;

public class PasswordHasherTests
{
    [Fact]
    public void Hash_ThenVerify_ReturnsTrue()
    {
        var hash = PasswordHasher.Hash("StrongPass123");

        Assert.NotEqual("StrongPass123", hash);
        Assert.True(PasswordHasher.Verify("StrongPass123", hash));
    }

    [Fact]
    public void Verify_WrongPassword_ReturnsFalse()
    {
        var hash = PasswordHasher.Hash("StrongPass123");

        Assert.False(PasswordHasher.Verify("wrong-password", hash));
    }

    [Fact]
    public void Hash_SamePassword_ProducesDifferentHashes()
    {
        var first = PasswordHasher.Hash("StrongPass123");
        var second = PasswordHasher.Hash("StrongPass123");

        Assert.NotEqual(first, second);
        Assert.True(PasswordHasher.Verify("StrongPass123", first));
        Assert.True(PasswordHasher.Verify("StrongPass123", second));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("210000.not-base64.not-base64")]
    [InlineData("0.c2FsdA==.aGFzaA==")]
    public void Verify_MalformedHash_ReturnsFalse(string malformedHash)
    {
        Assert.False(PasswordHasher.Verify("StrongPass123", malformedHash));
    }
}
