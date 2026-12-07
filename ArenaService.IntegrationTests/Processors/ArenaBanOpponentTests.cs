using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.EntityFrameworkCore;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Opponents picked before a ban are not shown or fought once the avatar is banned, and a
/// refresh still replaces them.
/// </summary>
public class ArenaBanOpponentTests : TicketPurchaseTestBase
{
    public ArenaBanOpponentTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task BannedOpponents_AreNotListedOrFought()
    {
        var me = await JoinAsync(new PrivateKey().Address);
        var normal = await JoinAsync(new PrivateKey().Address);
        var bannedAvatar = await JoinAsync(new PrivateKey().Address);
        var bannedAgent = new PrivateKey().Address;
        var avatarOfBannedAgent = await JoinAsync(bannedAgent, slot: 1);
        await AddOpponentsAsync(me, (normal, 1), (bannedAvatar, 2), (avatarOfBannedAgent, 3));
        var banList = new ArenaBanList([bannedAgent], [bannedAvatar]);

        await using var context = CreateContext();
        var repo = new AvailableOpponentRepository(context, banList);

        var listed = await repo.GetAvailableOpponents(me, Round.Id);
        Assert.Equal([normal], listed.Select(ao => ao.OpponentAvatarAddress));

        Assert.NotNull(await repo.GetAvailableOpponent(me, Round.Id, normal));
        Assert.Null(await repo.GetAvailableOpponent(me, Round.Id, bannedAvatar));
        Assert.Null(await repo.GetAvailableOpponent(me, Round.Id, avatarOfBannedAgent));

        // Without a ban list nothing changes.
        var unfiltered = new AvailableOpponentRepository(context);
        Assert.Equal(3, (await unfiltered.GetAvailableOpponents(me, Round.Id)).Count);
        Assert.NotNull(await unfiltered.GetAvailableOpponent(me, Round.Id, bannedAvatar));
    }

    [Fact]
    public async Task Refresh_ReplacesBannedOpponentsToo()
    {
        var me = await JoinAsync(new PrivateKey().Address);
        var normal = await JoinAsync(new PrivateKey().Address);
        var bannedAvatar = await JoinAsync(new PrivateKey().Address);
        var next = await JoinAsync(new PrivateKey().Address);
        await AddOpponentsAsync(me, (normal, 1), (bannedAvatar, 2));
        var banList = new ArenaBanList([], [bannedAvatar]);

        await using (var context = CreateContext())
        {
            await new AvailableOpponentRepository(context, banList).RefreshAvailableOpponents(
                Season.Id,
                Round.Id,
                me,
                [(next, 1)]
            );
        }

        await using var check = CreateContext();
        var active = await check
            .AvailableOpponents.AsNoTracking()
            .Where(ao => ao.AvatarAddress == me && ao.RoundId == Round.Id && ao.DeletedAt == null)
            .Select(ao => ao.OpponentAvatarAddress)
            .ToListAsync();
        Assert.Equal([next], active);
    }

    private async Task AddOpponentsAsync(
        Address me,
        params (Address Opponent, int GroupId)[] opponents
    )
    {
        await using var context = CreateContext();
        foreach (var (opponent, groupId) in opponents)
        {
            context.AvailableOpponents.Add(
                new AvailableOpponent
                {
                    AvatarAddress = me,
                    SeasonId = Season.Id,
                    RoundId = Round.Id,
                    OpponentAvatarAddress = opponent,
                    GroupId = groupId,
                }
            );
        }

        await context.SaveChangesAsync();
    }
}
