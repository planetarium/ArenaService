using System.Security.Claims;
using ArenaService.BackOffice.Authentication;
using ArenaService.BackOffice.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace ArenaService.BackOffice.Tests;

public class BackOfficeAccessTests
{
    private static GoogleAuthOptions Options(string? domains = null, string? emails = null)
    {
        var options = new GoogleAuthOptions();
        if (domains is not null)
        {
            options.AllowedDomains = domains;
        }

        if (emails is not null)
        {
            options.AllowedEmails = emails;
        }

        return options;
    }

    [Fact]
    public void DefaultOptions_AllowOnlyPlanetariumWorkspaceAccounts()
    {
        var options = Options();

        Assert.True(
            BackOfficeAccess.IsAllowedAtSignIn("dev@planetariumhq.com", "True", "planetariumhq.com", options)
        );
        Assert.True(
            BackOfficeAccess.IsAllowedAtSignIn("Dev@PlanetariumHQ.com", null, "planetariumhq.com", options)
        );
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn("someone@gmail.com", "True", null, options)
        );
    }

    [Fact]
    public void DomainEmailWithoutTheWorkspaceHostedDomain_IsRejected()
    {
        // A consumer Google account registered with a company address has no hd claim.
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn("dev@planetariumhq.com", "True", null, Options())
        );
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn("dev@planetariumhq.com", "True", "evil.com", Options())
        );
    }

    [Fact]
    public void UnverifiedEmail_IsRejected()
    {
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn("dev@planetariumhq.com", "False", "planetariumhq.com", Options())
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("@planetariumhq.com")]
    [InlineData("dev@")]
    [InlineData("dev@sub.planetariumhq.com")]
    [InlineData("dev@planetariumhq.com.evil.com")]
    public void MalformedOrLookalikeEmail_IsRejected(string? email)
    {
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn(email, "True", "planetariumhq.com", Options())
        );
    }

    [Fact]
    public void AllowedEmails_LetListedOutsideAccountsIn()
    {
        var options = Options(emails: "partner@gmail.com, other@example.com");

        Assert.True(BackOfficeAccess.IsAllowedAtSignIn("Partner@gmail.com", "True", null, options));
        Assert.False(BackOfficeAccess.IsAllowedAtSignIn("stranger@gmail.com", "True", null, options));
        Assert.False(BackOfficeAccess.IsAllowedAtSignIn("partner@gmail.com", "False", null, options));
    }

    [Fact]
    public void AllowedDomains_CanBeReplaced()
    {
        var options = Options(domains: "example.com");

        Assert.True(BackOfficeAccess.IsAllowedAtSignIn("a@example.com", "True", "example.com", options));
        Assert.False(
            BackOfficeAccess.IsAllowedAtSignIn("a@planetariumhq.com", "True", "planetariumhq.com", options)
        );
    }

    private static ClaimsPrincipal CookieUser(string email, string? hd = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.Email, email) };
        if (hd is not null)
        {
            claims.Add(new Claim(BackOfficeAccess.HostedDomainClaim, hd));
        }

        return new ClaimsPrincipal(
            new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)
        );
    }

    private static ClaimsPrincipal ApiKeyUser() =>
        new(
            new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, "ApiUser") },
                ApiKeyAuthenticationDefaults.AuthenticationScheme
            )
        );

    [Fact]
    public void IsAllowedUser_ChecksTheSignedInEmail()
    {
        Assert.True(BackOfficeAccess.IsAllowedUser(CookieUser("dev@planetariumhq.com"), Options()));
        Assert.True(
            BackOfficeAccess.IsAllowedUser(
                CookieUser("dev@planetariumhq.com", "planetariumhq.com"),
                Options()
            )
        );
        Assert.False(BackOfficeAccess.IsAllowedUser(CookieUser("someone@gmail.com"), Options()));
        Assert.False(
            BackOfficeAccess.IsAllowedUser(
                CookieUser("dev@planetariumhq.com", "evil.com"),
                Options()
            )
        );
        Assert.False(BackOfficeAccess.IsAllowedUser(new ClaimsPrincipal(new ClaimsIdentity()), Options()));
    }

    [Fact]
    public void IsAllowedUser_LetsApiKeyCallersThrough()
    {
        Assert.True(BackOfficeAccess.IsAllowedUser(ApiKeyUser(), Options()));
    }

    [Fact]
    public async Task DefaultPolicyRequirement_FollowsIsAllowedUser()
    {
        var monitor = new Mock<IOptionsMonitor<GoogleAuthOptions>>();
        monitor.SetupGet(m => m.CurrentValue).Returns(Options());
        var handler = new BackOfficeUserHandler(monitor.Object);

        async Task<bool> Evaluate(ClaimsPrincipal user)
        {
            var context = new AuthorizationHandlerContext(
                new[] { new BackOfficeUserRequirement() },
                user,
                null
            );
            await handler.HandleAsync(context);
            return context.HasSucceeded;
        }

        Assert.True(await Evaluate(CookieUser("dev@planetariumhq.com", "planetariumhq.com")));
        Assert.True(await Evaluate(ApiKeyUser()));
        Assert.False(await Evaluate(CookieUser("someone@gmail.com")));
    }

    private static TicketReceivedContext TicketFor(ClaimsPrincipal principal)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();
        var scheme = new AuthenticationScheme(
            GoogleDefaults.AuthenticationScheme,
            null,
            typeof(GoogleHandler)
        );
        return new TicketReceivedContext(
            httpContext,
            scheme,
            new GoogleOptions(),
            new AuthenticationTicket(principal, GoogleDefaults.AuthenticationScheme)
        );
    }

    private static ClaimsPrincipal GoogleUser(string email, string? hd, string verified = "True")
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Email, email),
            new(BackOfficeAccess.EmailVerifiedClaim, verified),
        };
        if (hd is not null)
        {
            claims.Add(new Claim(BackOfficeAccess.HostedDomainClaim, hd));
        }

        return new ClaimsPrincipal(
            new ClaimsIdentity(claims, GoogleDefaults.AuthenticationScheme)
        );
    }

    [Fact]
    public async Task OnTicketReceived_OutsideAccount_IsAnsweredWith403AndNotSignedIn()
    {
        var context = TicketFor(GoogleUser("someone@gmail.com", null));

        await BackOfficeAccess.OnTicketReceived(context, Options());

        Assert.True(context.Result?.Handled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task OnTicketReceived_WorkspaceAccount_GoesOnToSignIn()
    {
        var context = TicketFor(GoogleUser("dev@planetariumhq.com", "planetariumhq.com"));

        await BackOfficeAccess.OnTicketReceived(context, Options());

        Assert.Null(context.Result);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task DefaultPolicy_AsCombinedForPagesAndApiControllers()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.Configure<GoogleAuthOptions>(_ => { });
        services.AddBackOfficeAuthorization();
        await using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = provider.GetRequiredService<IAuthorizationService>();

        // Razor pages use [Authorize]; API controllers [Authorize(AuthenticationSchemes = ApiKey)].
        var pagePolicy = (
            await AuthorizationPolicy.CombineAsync(policyProvider, new[] { new AuthorizeAttribute() })
        )!;
        var apiPolicy = (
            await AuthorizationPolicy.CombineAsync(
                policyProvider,
                new[]
                {
                    new AuthorizeAttribute
                    {
                        AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme,
                    },
                }
            )
        )!;

        async Task<bool> Allowed(ClaimsPrincipal user, AuthorizationPolicy policy) =>
            (await authorization.AuthorizeAsync(user, null, policy)).Succeeded;

        Assert.True(await Allowed(CookieUser("dev@planetariumhq.com", "planetariumhq.com"), pagePolicy));
        Assert.False(await Allowed(CookieUser("someone@gmail.com"), pagePolicy));
        Assert.False(await Allowed(new ClaimsPrincipal(new ClaimsIdentity()), pagePolicy));
        Assert.True(await Allowed(ApiKeyUser(), apiPolicy));
        Assert.False(await Allowed(new ClaimsPrincipal(new ClaimsIdentity()), apiPolicy));
    }
}
