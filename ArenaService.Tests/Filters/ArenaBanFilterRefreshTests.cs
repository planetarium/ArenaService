namespace ArenaService.Tests.Filters;

using System.Net;
using System.Net.Http.Headers;
using global::ArenaService.Auth;
using global::ArenaService.Shared.Repositories;
using global::ArenaService.Shared.Services;
using global::ArenaService.Tests.Utils;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// With the ban list wired as in production (<see cref="Startup.AddArenaBan"/>), a ban added
/// to the database refuses the user's next request once the list is refreshed, and a lifted
/// ban lets them in again, with no restart.
/// </summary>
public class ArenaBanFilterRefreshTests : IAsyncLifetime
{
    private static readonly PrivateKey Key = new();

    private readonly FakeArenaBanRepository _bans = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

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
        Startup.AddArenaBan(
            builder.Services,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>())
                .Build()
        );
        builder.Services.AddSingleton<IArenaBanRepository>(_bans);
        builder.Services.AddScoped(_ => Moq.Mock.Of<IRankingRepository>());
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

    [Fact]
    public async Task ABanFromTheDatabase_TakesEffectAfterARefresh()
    {
        var provider = _app.Services.GetRequiredService<ArenaBanListProvider>();
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync()).StatusCode);

        _bans.Set([Key.Address], []);
        // Until the list is refreshed, requests are still checked against the last one.
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync()).StatusCode);
        await provider.RefreshAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeAsync()).StatusCode);

        _bans.Set([], []);
        await provider.RefreshAsync();
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync()).StatusCode);
    }

    private Task<HttpResponseMessage> ProbeAsync()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/ban-probe");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            ArenaBanFilterTests.CreateToken(Key, ArenaBanFilterTests.AvatarOf(Key.Address, 1))
        );
        return _client.SendAsync(request);
    }
}
