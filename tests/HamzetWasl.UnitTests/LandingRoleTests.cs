using HamzetWasl.Api.Controllers;
using Xunit;

namespace HamzetWasl.UnitTests;

public class LandingRoleTests
{
    [Theory]
    [InlineData("volunteer", "volunteer")]
    [InlineData("beneficiary", "beneficiary")]
    [InlineData("association", "association")]
    [InlineData("company", "company")]
    [InlineData("shop", "shop")]
    [InlineData("disabled_user", "beneficiary")]
    [InlineData("  Disabled_User ", "beneficiary")]
    [InlineData("BENEFICIARY", "beneficiary")]
    [InlineData("admin", "admin")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Role_is_normalised(string? input, string expected) =>
        Assert.Equal(expected, LandingController.NormalizeRole(input));
}
