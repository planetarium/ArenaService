namespace ArenaService.Filter;

using System;
using System.Security.Cryptography;
using System.Text;
using ArenaService.Options;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

public class BasicAuthDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    private readonly string _username;
    private readonly string _password;

    public BasicAuthDashboardAuthorizationFilter(IOptions<OpsConfigOptions> config)
    {
        _username = config.Value.HangfireUsername;
        _password = config.Value.HangfirePassword;
    }

    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        var authHeader = httpContext.Request.Headers["Authorization"].ToString();

        return AreCredentialsValid(authHeader, _username, _password);
    }

    /// <summary>
    /// Checks a <c>Basic</c> Authorization header against the configured credentials.
    /// Empty configured credentials reject everyone, a malformed header is rejected instead of
    /// throwing, and the values are compared in constant time.
    /// </summary>
    public static bool AreCredentialsValid(string? authHeader, string username, string password)
    {
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Basic "))
        {
            return false;
        }

        string credentials;
        try
        {
            credentials = Encoding.UTF8.GetString(
                Convert.FromBase64String(authHeader.Substring("Basic ".Length).Trim())
            );
        }
        catch (FormatException)
        {
            return false;
        }

        // RFC 7617: the user-id cannot contain a colon, the password can.
        var separator = credentials.IndexOf(':');
        if (separator < 0)
        {
            return false;
        }

        var userMatches = FixedTimeEquals(credentials[..separator], username);
        var passwordMatches = FixedTimeEquals(credentials[(separator + 1)..], password);
        return userMatches & passwordMatches;
    }

    private static bool FixedTimeEquals(string provided, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(provided)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected))
        );
}
