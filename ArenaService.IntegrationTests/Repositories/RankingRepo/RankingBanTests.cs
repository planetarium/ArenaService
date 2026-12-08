using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Constants;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using StackExchange.Redis;
using Xunit;

namespace ArenaService.IntegrationTests.Repositories.RankingRepo;

/// <summary>
/// Banned avatars are kept out of the Redis rankings: not written, removed when a ranking is
/// built, copied or purged, and never picked as an opponent.
/// </summary>
public class RankingBanTests : IClassFixture<RedisTestFixture>
{
    private const int DatabaseNumber = 3;
    private const int RoundInterval = 100;

    private readonly RedisTestFixture _fixture;
    private readonly IDatabase _db;

    public RankingBanTests(RedisTestFixture fixture)
    {
        _fixture = fixture;
        _db = fixture.GetDatabase(DatabaseNumber);
    }

    private RankingRepository Repo(ArenaBanList? banList) =>
        new(_fixture.Redis, DatabaseNumber, banList);

    private static string Member(Address avatar) =>
        string.Format(RankingRepository.ParticipantKeyFormat, avatar.ToHex().ToLower());

    private static List<Address> NewAvatars(int count) =>
        Enumerable.Range(0, count).Select(_ => new PrivateKey().Address).ToList();

    private async Task SeedAsync(int seasonId, int roundIndex, IEnumerable<(Address, int)> entries)
    {
        await _db.StringSetAsync(
            string.Format(RankingRepository.StatusKeyFormat, seasonId, roundIndex),
            RankingStatus.DONE.ToString()
        );
        var key = string.Format(RankingRepository.RankingKeyFormat, seasonId, roundIndex);
        foreach (var (avatar, score) in entries)
        {
            await _db.SortedSetAddAsync(key, Member(avatar), score);
        }
    }

    [Fact]
    public async Task InitRanking_LeavesBannedOutAndRemovesThoseAlreadyThere()
    {
        const int seasonId = 9101;
        var avatars = NewAvatars(4);
        var banned = avatars[0];
        var key = string.Format(RankingRepository.RankingKeyFormat, seasonId, 1);
        await _db.SortedSetAddAsync(key, Member(banned), 9999);

        var repo = Repo(new ArenaBanList([], [banned]));
        await repo.InitRankingAsync(
            avatars.Select((a, i) => (a, 1000 + i)).ToList(),
            seasonId,
            1,
            RoundInterval
        );

        Assert.Null(await _db.SortedSetScoreAsync(key, Member(banned)));
        Assert.Equal(3, await repo.GetRankingCountAsync(seasonId, 1));
        Assert.DoesNotContain(banned, (await repo.GetScoresAsync(seasonId, 1)).Select(s => s.AvatarAddress));
        Assert.Equal(1, await repo.GetRankAsync(avatars[3], seasonId, 1));

        await repo.UpdateScoreAsync(banned, seasonId, 1, 50);
        Assert.Null(await _db.SortedSetScoreAsync(key, Member(banned)));

        await repo.UpdateScoreAsync(avatars[1], seasonId, 1, 50);
        Assert.Equal(1051, await repo.GetScoreAsync(avatars[1], seasonId, 1));
    }

    [Fact]
    public async Task CopyRoundData_RemovesBanned()
    {
        const int seasonId = 9102;
        var avatars = NewAvatars(3);
        await SeedAsync(seasonId, 1, avatars.Select(a => (a, 1000)));

        var repo = Repo(new ArenaBanList([], [avatars[2]]));
        await repo.CopyRoundDataAsync(seasonId, 1, 2, RoundInterval);

        var copied = (await repo.GetScoresAsync(seasonId, 2)).Select(s => s.AvatarAddress).ToList();
        Assert.Equal(2, copied.Count);
        Assert.DoesNotContain(avatars[2], copied);
    }

    [Fact]
    public async Task SelectBattleOpponents_NeverPicksBanned()
    {
        const int seasonId = 9103;
        var avatars = NewAvatars(80);
        await SeedAsync(seasonId, 1, avatars.Select((a, i) => (a, 1000 + i * 10)));
        // Ban every other avatar of the ranking, so every group has banned candidates.
        var banned = avatars.Where((_, i) => i % 2 == 1 && i != 41).ToHashSet();
        var me = avatars[40];

        var repo = Repo(new ArenaBanList([], banned));
        for (var i = 0; i < 50; i++)
        {
            var opponents = await repo.SelectBattleOpponentsAsync(me, seasonId, 1, true);
            Assert.Equal(5, opponents.Count);
            Assert.All(opponents.Values, o => Assert.DoesNotContain(o.AvatarAddress, banned));
        }

        Assert.Equal(avatars.Count - banned.Count, await repo.GetRankingCountAsync(seasonId, 1));
    }

    [Fact]
    public async Task SelectBattleOpponents_PurgesAgainWithANewBanList()
    {
        const int seasonId = 9105;
        var avatars = NewAvatars(60);
        await SeedAsync(seasonId, 1, avatars.Select((a, i) => (a, 1000 + i * 10)));
        var me = avatars[30];
        var first = avatars[0];
        var second = avatars[59];

        await Repo(new ArenaBanList([], [first])).SelectBattleOpponentsAsync(me, seasonId, 1, true);
        Assert.Equal(59, await Repo(null).GetRankingCountAsync(seasonId, 1));

        // A refreshed ban list is a new snapshot, which purges the ranking again at once.
        await Repo(new ArenaBanList([], [first, second])).SelectBattleOpponentsAsync(
            me,
            seasonId,
            1,
            true
        );
        Assert.Equal(58, await Repo(null).GetRankingCountAsync(seasonId, 1));
    }

    [Fact]
    public async Task RemoveBannedAvatars_PurgesEveryRankingButNotClanRankings()
    {
        const int seasonId = 9104;
        var bannedAgent = new PrivateKey().Address;
        var bannedAvatar = Shared.Extensions.AddressExtension.Derive(bannedAgent, "avatar-state-0");
        var normal = new PrivateKey().Address;
        await SeedAsync(seasonId, 1, [(bannedAvatar, 1000), (normal, 1000)]);
        await SeedAsync(seasonId, 2, [(bannedAvatar, 1000), (normal, 1000)]);
        var clanKey = string.Format(ClanRankingRepository.ClanRankingFormat, seasonId, 1, 7);
        await _db.SortedSetAddAsync(clanKey, Member(bannedAvatar), 1000);

        Assert.Equal(0, await Repo(null).RemoveBannedAvatarsAsync());

        var removed = await Repo(new ArenaBanList([bannedAgent], [])).RemoveBannedAvatarsAsync();

        Assert.True(removed >= 2);
        foreach (var roundIndex in new[] { 1, 2 })
        {
            var key = string.Format(RankingRepository.RankingKeyFormat, seasonId, roundIndex);
            Assert.Null(await _db.SortedSetScoreAsync(key, Member(bannedAvatar)));
            Assert.NotNull(await _db.SortedSetScoreAsync(key, Member(normal)));
        }

        Assert.NotNull(await _db.SortedSetScoreAsync(clanKey, Member(bannedAvatar)));
    }
}
