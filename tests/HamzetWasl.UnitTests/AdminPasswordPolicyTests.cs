using HamzetWasl.Infrastructure.Persistence;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class AdminPasswordPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_password_is_refused_everywhere(string? password)
    {
        Assert.NotNull(AdminPasswordPolicy.Validate(password, true));
        Assert.NotNull(AdminPasswordPolicy.Validate(password, false));
    }

    [Theory]
    [InlineData("short1A!")]
    [InlineData("alllowercaseletters")]
    [InlineData("Admin-Password-2026!")]
    public void Weak_passwords_are_refused_outside_development(string password) =>
        Assert.NotNull(AdminPasswordPolicy.Validate(password, false));

    [Fact]
    public void A_long_mixed_password_is_accepted_and_development_is_lenient()
    {
        Assert.Null(AdminPasswordPolicy.Validate("k9T!vR2#qLm8Zx4w", false));
        Assert.Null(AdminPasswordPolicy.Validate("dev-pass", true));
    }
}
