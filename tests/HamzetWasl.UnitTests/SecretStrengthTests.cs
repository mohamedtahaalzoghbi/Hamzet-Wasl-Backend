using HamzetWasl.Infrastructure.Configuration;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class SecretStrengthTests
{
    private const string Good = "k9T7vR2qLm8Zx4wB6nYc1Hd5Fg3Js0Pa";

    [Theory]
    [InlineData(null)]
    [InlineData("too-short")]
    public void Short_or_missing_secrets_fail_everywhere(string? value)
    {
        Assert.Throws<InvalidOperationException>(() => SecretStrength.RequireStrongSecret("X", value, true));
        Assert.Throws<InvalidOperationException>(() => SecretStrength.RequireStrongSecret("X", value, false));
    }

    [Theory]
    [InlineData("DEV-ONLY-local-jwt-key-change-me-0123456789")]
    [InlineData("YOUR_SECRET_VALUE_REPLACE_ME_0123456789")]
    [InlineData("abababababababababababababababababab")]
    public void Placeholders_and_low_variety_values_fail_outside_development(string value)
    {
        Assert.Throws<InvalidOperationException>(() => SecretStrength.RequireStrongSecret("X", value, false));
        Assert.Equal(value, SecretStrength.RequireStrongSecret("X", value, true));
    }

    [Fact]
    public void A_random_looking_secret_passes() => Assert.Equal(Good, SecretStrength.RequireStrongSecret("X", Good, false));
}
