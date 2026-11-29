using HamzetWasl.Api.Middleware;
using Xunit;

namespace HamzetWasl.UnitTests;

public class RequestIdValidationTests
{
    [Theory]
    [InlineData("abc-123_X.y", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("line\r\nbreak", false)]
    [InlineData("<script>", false)]
    public void Request_id_must_be_short_and_plain(string value, bool expected) =>
        Assert.Equal(expected, TraceIdMiddleware.IsValidRequestId(value));

    [Fact]
    public void Request_id_over_64_characters_is_refused() =>
        Assert.False(TraceIdMiddleware.IsValidRequestId(new string('a', 65)));
}
