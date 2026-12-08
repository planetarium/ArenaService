using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using ArenaService.Worker;
using Libplanet.Crypto;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArenaService.Tests.Worker;

public class ArenaBanRankingPurgerTests
{
    private readonly Mock<IRankingRepository> _rankingRepo = new();
    private readonly ArenaBanRankingPurger _purger;

    public ArenaBanRankingPurgerTests()
    {
        _rankingRepo.Setup(r => r.RemoveBannedAvatarsAsync()).ReturnsAsync(1);
        var services = new ServiceCollection();
        services.AddScoped(_ => _rankingRepo.Object);
        _purger = new ArenaBanRankingPurger(
            NullLogger<ArenaBanRankingPurger>.Instance,
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()
        );
    }

    private Task NotifyAsync(ArenaBanList banList) =>
        _purger.OnBanListRefreshedAsync(banList, CancellationToken.None);

    private void AssertPurges(int times) =>
        _rankingRepo.Verify(r => r.RemoveBannedAvatarsAsync(), Times.Exactly(times));

    [Fact]
    public async Task NoBans_PurgeNothing()
    {
        await NotifyAsync(ArenaBanList.Empty);

        AssertPurges(0);
    }

    [Fact]
    public async Task PurgesAtStartup_AndAgainOnlyWhenAvatarsAreNewlyBanned()
    {
        var avatar = new PrivateKey().Address;
        var agent = new PrivateKey().Address;

        await NotifyAsync(new ArenaBanList([], [avatar]));
        AssertPurges(1);

        // The same list after a refresh: nothing to do.
        await NotifyAsync(new ArenaBanList([], [avatar]));
        AssertPurges(1);

        // A newly banned agent bans its avatar slots, which are purged.
        await NotifyAsync(new ArenaBanList([agent], [avatar]));
        AssertPurges(2);

        // Lifting a ban needs no purge.
        await NotifyAsync(new ArenaBanList([], [avatar]));
        AssertPurges(2);

        // Banning it again does.
        await NotifyAsync(new ArenaBanList([agent], [avatar]));
        AssertPurges(3);
    }

    [Fact]
    public async Task AFailedPurge_IsTriedAgainAfterTheNextRefresh()
    {
        var banList = new ArenaBanList([], [new PrivateKey().Address]);
        _rankingRepo
            .SetupSequence(r => r.RemoveBannedAvatarsAsync())
            .ThrowsAsync(new InvalidOperationException("redis is down"))
            .ReturnsAsync(1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => NotifyAsync(banList));
        await NotifyAsync(banList);
        await NotifyAsync(banList);

        AssertPurges(2);
    }
}
