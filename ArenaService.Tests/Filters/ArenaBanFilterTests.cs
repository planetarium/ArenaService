namespace ArenaService.Tests.Filters;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using global::ArenaService.Auth;
using global::ArenaService.Shared.Extensions;
using global::ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

/// <summary>
/// Sends real ES256K requests through the API's routing, authentication and the global filters
/// of <see cref="Startup.AddApiFilters"/>, and checks that a banned agent or avatar is refused
/// with 403 on every arena route before the controller runs.
/// </summary>
public class ArenaBanFilterTests : IAsyncLifetime
{
    private static readonly PrivateKey BannedAgentKey = new();
    private static readonly PrivateKey BannedAvatarOwnerKey = new();
    private static readonly PrivateKey NormalKey = new();
    private static readonly Address BannedAvatar = AvatarOf(BannedAvatarOwnerKey.Address, 0);
    private static readonly Address BannedAgentsOtherAvatar = AvatarOf(BannedAgentKey.Address, 2);

    // An avatar that is not banned.
    private const string SomeAvatar = "0x1c2ae97380CFB4F732049e454F6D9A25D4967c6f";

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    /// <summary>Every arena route that takes an authenticated user, writes first.</summary>
    public static TheoryData<string, string> ArenaRoutes =>
        new()
        {
            { "POST", "/users" },
            { "POST", $"/battle/token?opponentAvatarAddress={SomeAvatar}" },
            { "POST", "/battle/1/request" },
            { "POST", "/tickets/battle/purchase" },
            { "POST", "/tickets/refresh/purchase" },
            { "POST", "/available-opponents/refresh" },
            { "GET", "/available-opponents" },
            { "GET", "/battle/1" },
            { "GET", "/tickets/battle" },
            { "GET", "/tickets/refresh" },
            { "GET", "/tickets/battle/purchase-logs/1" },
            { "GET", "/tickets/refresh/purchase-logs/1" },
            { "GET", "/info" },
            { "GET", "/clans/leaderboard" },
            { "GET", "/users/classify-by-championship/medals/1" },
            { "GET", $"/users/{SomeAvatar}" },
            { "GET", "/leaderboard/count?seasonId=1&roundIndex=1" },
        };

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                ApplicationName = typeof(Startup).Assembly.GetName().Name,
                EnvironmentName = "Production",
            }
        );
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IArenaBanListSource>(
            new ArenaBanList([BannedAgentKey.Address], [BannedAvatar])
        );
        builder
            .Services.AddControllers(Startup.AddApiFilters)
            .AddApplicationPart(typeof(Startup).Assembly)
            .AddApplicationPart(typeof(BanProbeController).Assembly);
        builder
            .Services.AddAuthentication("ES256K")
            .AddScheme<ES256KAuthenticationOptions, ES256KAuthenticationHandler>(
                "ES256K",
                _ => { }
            );

        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    [MemberData(nameof(ArenaRoutes))]
    public async Task BannedAgent_IsRefused(string method, string path)
    {
        // The token is for an avatar slot of the banned agent that is not listed by itself.
        var response = await SendAsync(method, path, BannedAgentKey, slot: 2);

        await AssertBannedAsync(response);
    }

    [Theory]
    [MemberData(nameof(ArenaRoutes))]
    public async Task BannedAvatar_IsRefused(string method, string path)
    {
        var response = await SendAsync(method, path, BannedAvatarOwnerKey, slot: 0);

        await AssertBannedAsync(response);
    }

    [Fact]
    public async Task OtherAvatarOfTheBannedAvatarsAgent_IsNotRefused()
    {
        var response = await SendAsync("GET", "/ban-probe", BannedAvatarOwnerKey, slot: 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task NormalUser_IsNotRefused()
    {
        var response = await SendAsync("GET", "/ban-probe", NormalKey, slot: 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task NormalUser_AskingForABannedOpponent_IsRefused()
    {
        var response = await SendAsync(
            "POST",
            $"/battle/token?opponentAvatarAddress=0x{BannedAvatar.ToHex().ToUpper()}",
            NormalKey,
            slot: 0
        );

        await AssertBannedAsync(response);
    }

    [Fact]
    public async Task NormalUser_AskingForAnAvatarOfABannedAgent_IsRefused()
    {
        var response = await SendAsync(
            "GET",
            $"/users/{BannedAgentsOtherAvatar.ToHex()}",
            NormalKey,
            slot: 0
        );

        await AssertBannedAsync(response);
    }

    [Fact]
    public async Task Unauthenticated_IsStillUnauthorized()
    {
        var response = await _client.PostAsync("/battle/token", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(
        string method,
        string path,
        PrivateKey key,
        int slot
    )
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            CreateToken(key, AvatarOf(key.Address, slot))
        );
        if (method == "POST")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        return await _client.SendAsync(request);
    }

    private static async Task AssertBannedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(
            global::ArenaService.Filter.ArenaBanFilter.BannedMessage,
            await response.Content.ReadAsStringAsync()
        );
    }

    internal static Address AvatarOf(Address agent, int slot) =>
        agent.Derive($"avatar-state-{slot}");

    /// <summary>A token as the clients make it (see ES256KAuthenticationHandlerTests).</summary>
    internal static string CreateToken(PrivateKey key, Address avatar)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new
        {
            iss = "user",
            avt_adr = avatar.ToHex(),
            sub = key.PublicKey.ToHex(true),
            role = "User",
            iat = now,
            exp = now + 3600,
        };
        var payloadBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload));
        var header = JsonConvert.SerializeObject(new { alg = "ES256K", typ = "JWT" });
        return $"{Convert.ToBase64String(Encoding.UTF8.GetBytes(header))}."
            + $"{Convert.ToBase64String(payloadBytes)}."
            + Convert.ToBase64String(key.Sign(payloadBytes));
    }
}

/// <summary>An authenticated route that needs no services, to see who gets through.</summary>
[Route("ban-probe")]
[ApiController]
public class BanProbeController : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "User", AuthenticationSchemes = "ES256K")]
    public IActionResult Get() => Ok("ok");
}
