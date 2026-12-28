using ChatRoom.Api.Security;
using Xunit;

namespace ChatRoom.Tests;

public class ProductionConfigValidatorTests
{
    private const string ValidKey = "test_signing_key_1234567890_abcdefghijklmnop"; // 45 bytes

    [Fact]
    public void ValidateJwtSigningKey_MissingKey_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ProductionConfigValidator.ValidateJwtSigningKey(null));
        Assert.Contains("Jwt:SigningKey", ex.Message);
        Assert.DoesNotContain(ValidKey, ex.Message);
    }

    [Fact]
    public void ValidateJwtSigningKey_EmptyKey_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => ProductionConfigValidator.ValidateJwtSigningKey(""));
    }

    [Fact]
    public void ValidateJwtSigningKey_ShortKey_Throws()
    {
        var shortKey = new string('a', 31); // 31 bytes
        var ex = Assert.Throws<InvalidOperationException>(
            () => ProductionConfigValidator.ValidateJwtSigningKey(shortKey));
        Assert.Contains("too short", ex.Message);
        Assert.DoesNotContain(shortKey, ex.Message);
    }

    [Fact]
    public void ValidateJwtSigningKey_Exactly32Bytes_Valid()
    {
        var key32 = new string('a', 32);
        ProductionConfigValidator.ValidateJwtSigningKey(key32);
    }

    [Fact]
    public void ValidateJwtSigningKey_LongerKey_Valid()
    {
        ProductionConfigValidator.ValidateJwtSigningKey(ValidKey);
    }

    [Fact]
    public void ValidateJwtSigningKey_MultibyteByteCountBased()
    {
        // 16 'é' characters = 32 UTF-8 bytes but only 16 chars.
        var multibyteKey = string.Join("", Enumerable.Repeat("é", 16));
        Assert.Equal(32, System.Text.Encoding.UTF8.GetByteCount(multibyteKey));
        ProductionConfigValidator.ValidateJwtSigningKey(multibyteKey);
    }

    [Fact]
    public void ValidateProductionAllowedHosts_ExplicitHosts_Valid()
    {
        ProductionConfigValidator.ValidateProductionAllowedHosts(
            new[] { "api.example.com", "localhost" });
    }

    [Fact]
    public void ValidateProductionAllowedHosts_Wildcard_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => ProductionConfigValidator.ValidateProductionAllowedHosts(new[] { "*" }));
    }

    [Fact]
    public void ValidateProductionAllowedHosts_Empty_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => ProductionConfigValidator.ValidateProductionAllowedHosts(Array.Empty<string>()));
    }
}