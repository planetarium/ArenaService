using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;

namespace ArenaService.Worker;

/// <summary>
/// Removes banned avatars from the rankings already in Redis whenever the ban list
/// (<see cref="ArenaBanListProvider"/>) bans an avatar it has not purged yet: at startup and
/// after a refresh that finds new bans, so a ban added through the back office leaves the
/// current round's ranks within one refresh interval. A purge that fails is tried again after
/// the next refresh. Rankings built or updated afterwards leave banned avatars out by
/// themselves (<see cref="RankingRepository"/>).
/// </summary>
public class ArenaBanRankingPurger : IArenaBanListObserver
{
    private readonly ILogger<ArenaBanRankingPurger> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private IReadOnlySet<Address> _purged = new HashSet<Address>();

    public ArenaBanRankingPurger(
        ILogger<ArenaBanRankingPurger> logger,
        IServiceScopeFactory scopeFactory
    )
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public async Task OnBanListRefreshedAsync(
        ArenaBanList banList,
        CancellationToken cancellationToken
    )
    {
        var banned = banList.BannedAvatarAddresses;
        var newlyBanned = banned.Count(a => !_purged.Contains(a));
        if (newlyBanned == 0)
        {
            if (banned.Count != _purged.Count)
            {
                // Forget lifted bans, so that banning them again purges them again.
                _purged = banned.ToHashSet();
            }

            return;
        }

        // The scope's ranking repository uses the ban list in force, which is this one or a
        // newer one.
        using var scope = _scopeFactory.CreateScope();
        var rankingRepo = scope.ServiceProvider.GetRequiredService<IRankingRepository>();
        var removed = await rankingRepo.RemoveBannedAvatarsAsync();
        _purged = banned.ToHashSet();
        _logger.LogInformation(
            "Removed {Count} banned avatar entries from the rankings "
                + "({NewlyBanned} newly banned avatars)",
            removed,
            newlyBanned
        );
    }
}
