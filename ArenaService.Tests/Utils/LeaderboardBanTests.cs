using System.Text;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;

namespace ArenaService.Tests.Utils;

/// <summary>
/// The season leaderboard, which the completed leaderboard API and the settlement CSVs are
/// built from, leaves banned agents and avatars out and ranks the rest without them.
/// </summary>
public class LeaderboardBanTests
{
    private static Participant Participant(Address agent, int slot, int score)
    {
        var avatar = agent.Derive($"avatar-state-{slot}");
        return new Participant
        {
            AvatarAddress = avatar,
            SeasonId = 1,
            Score = score,
            User = new User
            {
                AvatarAddress = avatar,
                AgentAddress = agent,
                NameWithHash = $"avatar#{avatar.ToHex()[..4]}",
                PortraitId = 1,
                Cp = 1,
                Level = 1,
            },
        };
    }

    [Fact]
    public void BannedAgentsAndAvatars_AreLeftOutAndTheRestRanked()
    {
        var bannedAgent = new PrivateKey().Address;
        var cheater = Participant(bannedAgent, 0, 5000);
        var cheatersAlt = Participant(bannedAgent, 1, 4000);
        var bannedAvatar = Participant(new PrivateKey().Address, 0, 3000);
        var first = Participant(new PrivateKey().Address, 0, 2000);
        var second = Participant(new PrivateKey().Address, 0, 1500);
        var tiedA = Participant(new PrivateKey().Address, 0, 1000);
        var tiedB = Participant(new PrivateKey().Address, 0, 1000);
        var banList = new ArenaBanList([bannedAgent], [bannedAvatar.AvatarAddress]);

        var leaderboard = LeaderboardRepository.RankLeaderboard(
            [cheater, cheatersAlt, bannedAvatar, first, second, tiedA, tiedB],
            banList
        );

        Assert.Equal(
            [
                (first.AvatarAddress, 2000, 1),
                (second.AvatarAddress, 1500, 2),
                (tiedA.AvatarAddress, 1000, 4),
                (tiedB.AvatarAddress, 1000, 4),
            ],
            leaderboard
                .Select(e => (e.Participant.AvatarAddress, e.Score, e.Rank))
                .OrderBy(e => e.Rank)
                .ThenBy(e => e.AvatarAddress == tiedA.AvatarAddress ? 0 : 1)
                .ToList()
        );

        var csv = Encoding.UTF8.GetString(LeaderboardRepository.BuildLeaderboardCsv(leaderboard));
        Assert.DoesNotContain(bannedAgent.ToString().ToLower(), csv);
        Assert.DoesNotContain(bannedAvatar.AvatarAddress.ToString().ToLower(), csv);
        Assert.Contains(first.AvatarAddress.ToString().ToLower(), csv);
    }

    [Fact]
    public void EmptyBanList_KeepsTheLeaderboardAsBefore()
    {
        var agent = new PrivateKey().Address;
        var best = Participant(agent, 0, 3000);
        var sameAgent = Participant(agent, 1, 2500);
        var other = Participant(new PrivateKey().Address, 0, 2000);

        var leaderboard = LeaderboardRepository.RankLeaderboard(
            [other, sameAgent, best],
            ArenaBanList.Empty
        );

        // One row per agent (its best avatar), as before.
        Assert.Equal(
            [(best.AvatarAddress, 1), (other.AvatarAddress, 2)],
            leaderboard.Select(e => (e.Participant.AvatarAddress, e.Rank)).ToList()
        );
    }
}
