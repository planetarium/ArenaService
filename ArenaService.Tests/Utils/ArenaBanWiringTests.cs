using System.Reflection;
using ArenaService.Shared.Data;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;

namespace ArenaService.Tests.Utils;

/// <summary>
/// The repositories take the ban list as an optional constructor parameter; check that the
/// container fills it with the live ban list rather than leaving the empty default, and that
/// the database bans are read in the background.
/// </summary>
public class ArenaBanWiringTests
{
    [Fact]
    public async Task Repositories_GetTheBanListInForce()
    {
        var configuredAvatar = new PrivateKey().Address;
        var dbAgent = new PrivateKey().Address;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ArenaBan:AvatarAddresses"] = configuredAvatar.ToString(),
                }
            )
            .Build();
        var redis = new Mock<IConnectionMultiplexer>();
        redis
            .Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
            .Returns(Mock.Of<IDatabase>());
        var bans = new FakeArenaBanRepository();
        bans.Set([dbAgent], []);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddArenaBanList(configuration);
        services.AddSingleton<IArenaBanRepository>(bans);
        services.AddSingleton(redis.Object);
        services.AddDbContext<ArenaDbContext>(o => o.UseNpgsql("Host=localhost"));
        services.AddScoped<IRankingRepository, RankingRepository>();
        services.AddScoped<ILeaderboardRepository, LeaderboardRepository>();
        services.AddScoped<IAvailableOpponentRepository, AvailableOpponentRepository>();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var refresher = Assert.Single(
            provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
        );
        Assert.IsType<ArenaBanListRefresher>(refresher);
        Assert.Equal(ArenaBanListRefresher.DefaultInterval, ((ArenaBanListRefresher)refresher).Interval);
        await refresher.StartAsync(CancellationToken.None);
        await refresher.StopAsync(CancellationToken.None);

        using var scope = provider.CreateScope();
        var banListProvider = provider.GetRequiredService<ArenaBanListProvider>();
        Assert.True(banListProvider.Current.IsAvatarBanned(configuredAvatar));
        Assert.True(banListProvider.Current.IsAgentBanned(dbAgent));

        // The repositories read the live list, not a copy taken when they were created.
        Assert.Same(
            banListProvider,
            BanListOf(scope.ServiceProvider.GetRequiredService<IRankingRepository>())
        );
        Assert.Same(
            banListProvider,
            BanListOf(scope.ServiceProvider.GetRequiredService<ILeaderboardRepository>())
        );
        Assert.Same(
            banListProvider,
            BanListOf(scope.ServiceProvider.GetRequiredService<IAvailableOpponentRepository>())
        );
    }

    [Fact]
    public async Task TheApi_PurgesTheRankingsWhenARefreshFindsNewBans()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["ArenaBan:RefreshSeconds"] = "1" }
            )
            .Build();
        var bans = new FakeArenaBanRepository();
        var rankingRepo = new Mock<IRankingRepository>();
        var services = new ServiceCollection();
        services.AddLogging();
        Startup.AddArenaBan(services, configuration);
        services.AddSingleton<IArenaBanRepository>(bans);
        services.AddScoped(_ => rankingRepo.Object);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var refresher = provider.GetRequiredService<ArenaBanListRefresher>();

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            // Nothing is banned yet, so nothing is purged.
            await WaitUntilAsync(() => bans.Reads >= 2);
            rankingRepo.Verify(r => r.RemoveBannedAvatarsAsync(), Times.Never);

            // A ban added to the database is purged after the next refresh, without a restart.
            bans.Set([new PrivateKey().Address], []);
            await WaitUntilAsync(() =>
                rankingRepo.Invocations.Any(i =>
                    i.Method.Name == nameof(IRankingRepository.RemoveBannedAvatarsAsync)
                )
            );
        }
        finally
        {
            await refresher.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out");
            await Task.Delay(20);
        }
    }

    private static object? BanListOf(object repository) =>
        repository
            .GetType()
            .GetField("_banList", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(repository);
}
