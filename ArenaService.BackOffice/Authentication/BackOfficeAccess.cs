using System.Security.Claims;
using ArenaService.BackOffice.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ArenaService.BackOffice.Authentication;

/// <summary>
/// Who may use the back office UI: Google accounts of the allowed Workspace domains
/// (planetariumhq.com by default) and the emails listed in
/// <see cref="GoogleAuthOptions.AllowedEmails"/>. API callers are authenticated by
/// <see cref="ApiKeyAuthenticationHandler"/> instead.
/// </summary>
public static class BackOfficeAccess
{
    /// <summary>The Google Workspace domain of the account (Google's <c>hd</c>).</summary>
    public const string HostedDomainClaim = "hd";

    /// <summary>Google's <c>email_verified</c>.</summary>
    public const string EmailVerifiedClaim = "email_verified";

    /// <summary>
    /// Checks the account Google signed in, before the sign-in cookie is issued. A domain
    /// account must be verified and belong to that Workspace (<c>hd</c> equals the domain), so
    /// a consumer Google account registered with a company address is not enough.
    /// </summary>
    public static bool IsAllowedAtSignIn(
        string? email,
        string? emailVerified,
        string? hostedDomain,
        GoogleAuthOptions options
    )
    {
        if (
            emailVerified is not null
            && !string.Equals(emailVerified, "true", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        if (IsListedEmail(email, options))
        {
            return true;
        }

        return DomainOf(email) is { } domain
            && IsAllowedDomain(domain, options)
            && string.Equals(hostedDomain, domain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The default authorization rule: an API key caller, or a signed-in user whose email is
    /// allowed. Also covers cookies issued before the sign-in check existed; a recorded
    /// hosted domain must match the email's domain.
    /// </summary>
    public static bool IsAllowedUser(ClaimsPrincipal user, GoogleAuthOptions options)
    {
        if (
            user.Identities.Any(i =>
                i.IsAuthenticated
                && i.AuthenticationType == ApiKeyAuthenticationDefaults.AuthenticationScheme
            )
        )
        {
            return true;
        }

        if (user.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var email = user.FindFirst(ClaimTypes.Email)?.Value;
        if (IsListedEmail(email, options))
        {
            return true;
        }

        var hostedDomain = user.FindFirst(HostedDomainClaim)?.Value;
        return DomainOf(email) is { } domain
            && IsAllowedDomain(domain, options)
            && (
                hostedDomain is null
                || string.Equals(hostedDomain, domain, StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Google <c>OnTicketReceived</c>: answers 403 and skips the sign-in for an account that
    /// is not allowed, so no back office cookie is issued for it.
    /// </summary>
    public static async Task OnTicketReceived(
        TicketReceivedContext context,
        GoogleAuthOptions options
    )
    {
        var principal = context.Principal;
        var allowed =
            principal is not null
            && IsAllowedAtSignIn(
                principal.FindFirst(ClaimTypes.Email)?.Value,
                principal.FindFirst(EmailVerifiedClaim)?.Value,
                principal.FindFirst(HostedDomainClaim)?.Value,
                options
            );
        if (allowed)
        {
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("This Google account is not allowed to use the back office.");
        context.HandleResponse();
    }

    /// <summary>
    /// Makes <see cref="IsAllowedUser"/> part of the default authorization policy, so every
    /// <c>[Authorize]</c> page and endpoint requires it on top of being signed in.
    /// </summary>
    public static IServiceCollection AddBackOfficeAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, BackOfficeUserHandler>();
        services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new BackOfficeUserRequirement())
                .Build();
        });
        return services;
    }

    private static bool IsListedEmail(string? email, GoogleAuthOptions options) =>
        !string.IsNullOrEmpty(email)
        && Split(options.AllowedEmails)
            .Contains(email, StringComparer.OrdinalIgnoreCase);

    private static bool IsAllowedDomain(string domain, GoogleAuthOptions options) =>
        Split(options.AllowedDomains).Contains(domain, StringComparer.OrdinalIgnoreCase);

    private static string? DomainOf(string? email)
    {
        if (string.IsNullOrEmpty(email))
        {
            return null;
        }

        var at = email.LastIndexOf('@');
        return at > 0 && at < email.Length - 1 ? email[(at + 1)..] : null;
    }

    private static IEnumerable<string> Split(string values) =>
        values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Requirement of the default policy, checked by <see cref="BackOfficeUserHandler"/>.</summary>
public class BackOfficeUserRequirement : IAuthorizationRequirement { }

public class BackOfficeUserHandler : AuthorizationHandler<BackOfficeUserRequirement>
{
    private readonly IOptionsMonitor<GoogleAuthOptions> _options;

    public BackOfficeUserHandler(IOptionsMonitor<GoogleAuthOptions> options)
    {
        _options = options;
    }

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        BackOfficeUserRequirement requirement
    )
    {
        if (BackOfficeAccess.IsAllowedUser(context.User, _options.CurrentValue))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
