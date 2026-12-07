using System.Text;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;

namespace ArenaService.Tests.Utils;

public class LeaderboardCsvTests
{
    [Theory]
    [InlineData("Alice <size=80%><color=#A68F7E>#1a2b</color></size>", "Alice <size=80%><color=#A68F7E>#1a2b</color></size>")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+cmd", "'+cmd")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    [InlineData("=HYPERLINK(\"http://x\",\"y\")", "\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\"")]
    [InlineData("", "")]
    public void ToCsvField_EscapesFormulasAndSeparators(string value, string expected)
    {
        Assert.Equal(expected, value.ToCsvField());
    }

    [Fact]
    public void BuildLeaderboardCsv_KeepsOneRowPerParticipantWhateverTheName()
    {
        var agent = new PrivateKey().Address;
        var avatar = agent.Derive("avatar-state-0");
        var participant = new Participant
        {
            AvatarAddress = avatar,
            SeasonId = 1,
            TotalWin = 3,
            TotalLose = 1,
            User = new User
            {
                AvatarAddress = avatar,
                AgentAddress = agent,
                NameWithHash = "=1+1,x\r\nevil",
                PortraitId = 1,
                Cp = 1,
                Level = 42,
            },
        };

        var csv = Encoding.UTF8.GetString(
            LeaderboardRepository.BuildLeaderboardCsv(new[] { (participant, 1234, 1) })
        );

        var expected =
            "avatar_address,agent_address,name_with_hash,ranking,score,total_win,total_lose,level"
            + Environment.NewLine
            + $"{avatar.ToString().ToLower()},{agent.ToString().ToLower()},"
            + "\"'=1+1,x\r\nevil\",1,1234,3,1,42"
            + Environment.NewLine;
        Assert.Equal(expected, csv);
    }
}
