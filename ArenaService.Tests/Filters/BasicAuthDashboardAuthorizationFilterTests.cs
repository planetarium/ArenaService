using System.Text;
using ArenaService.Filter;

namespace ArenaService.Tests.Filters;

public class BasicAuthDashboardAuthorizationFilterTests
{
    private const string User = "ops";
    private const string Password = "s3cret:with-colon";

    private static string Basic(string credentials) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));

    [Fact]
    public void MatchingCredentials_AreAccepted()
    {
        Assert.True(
            BasicAuthDashboardAuthorizationFilter.AreCredentialsValid(
                Basic($"{User}:{Password}"),
                User,
                Password
            )
        );
    }

    [Theory]
    [InlineData("ops:wrong")]
    [InlineData("other:s3cret:with-colon")]
    [InlineData("ops")]
    [InlineData(":")]
    public void WrongCredentials_AreRejected(string credentials)
    {
        Assert.False(
            BasicAuthDashboardAuthorizationFilter.AreCredentialsValid(
                Basic(credentials),
                User,
                Password
            )
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer abc")]
    [InlineData("Basic not-base64!!")]
    public void MissingOrMalformedHeader_IsRejected(string? header)
    {
        Assert.False(
            BasicAuthDashboardAuthorizationFilter.AreCredentialsValid(header, User, Password)
        );
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("ops", "")]
    [InlineData("", "pw")]
    public void UnconfiguredCredentials_RejectEveryone(string user, string password)
    {
        Assert.False(
            BasicAuthDashboardAuthorizationFilter.AreCredentialsValid(
                Basic($"{user}:{password}"),
                user,
                password
            )
        );
    }
}
