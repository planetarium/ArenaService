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
/// container fills it with the configured list rather than leaving the empty default.
/// </summary>
public class ArenaBanWiringTests
{
    [Fact]
    public void Repositories_GetTheConfiguredBanList()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ArenaBan:AvatarAddresses"] = new PrivateKey().Address.ToString(),
                }
            )
            .Build();
        var redis = new Mock<IConnectionMultiplexer>();
        redis
            .Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
            .Returns(Mock.Of<IDatabase>());

        var services = new ServiceCollection();
        services.AddArenaBanList(configuration);
        services.AddSingleton(redis.Object);
        services.AddDbContext<ArenaDbContext>(o => o.UseNpgsql("Host=localhost"));
        services.AddScoped<IRankingRepository, RankingRepository>();
        services.AddScoped<ILeaderboardRepository, LeaderboardRepository>();
        services.AddScoped<IAvailableOpponentRepository, AvailableOpponentRepository>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var banList = provider.GetRequiredService<ArenaBanList>();
        Assert.False(banList.IsEmpty);

        Assert.Same(banList, BanListOf(scope.ServiceProvider.GetRequiredService<IRankingRepository>()));
        Assert.Same(banList, BanListOf(scope.ServiceProvider.GetRequiredService<ILeaderboardRepository>()));
        Assert.Same(
            banList,
            BanListOf(scope.ServiceProvider.GetRequiredService<IAvailableOpponentRepository>())
        );
    }

    private static object? BanListOf(object repository) =>
        repository
            .GetType()
            .GetField("_banList", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(repository);
}
