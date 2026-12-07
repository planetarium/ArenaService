using ArenaService.Shared.Extensions;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.Extensions.Configuration;

namespace ArenaService.Tests.Utils;

public class ArenaBanListTests
{
    private static readonly Address Agent = new PrivateKey().Address;
    private static readonly Address Avatar = new PrivateKey().Address;

    private static ArenaBanList FromConfig(Dictionary<string, string?> values) =>
        ArenaBanList.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build()
        );

    private static Address AvatarOf(Address agent, int slot) =>
        agent.Derive($"avatar-state-{slot}");

    [Fact]
    public void NoConfiguration_BansNoOne()
    {
        var banList = FromConfig(new());

        Assert.True(banList.IsEmpty);
        Assert.False(banList.IsAgentBanned(Agent));
        Assert.False(banList.IsAvatarBanned(Avatar));
        Assert.Null(banList.FindBanned([Agent], [Avatar]));
    }

    [Fact]
    public void EmptyValues_BanNoOne()
    {
        var banList = FromConfig(
            new() { ["ArenaBan:AgentAddresses"] = "", ["ArenaBan:AvatarAddresses"] = " , " }
        );

        Assert.True(banList.IsEmpty);
    }

    [Fact]
    public void CommaSeparated_IgnoresCasePrefixAndSpaces()
    {
        var other = new PrivateKey().Address;
        var banList = FromConfig(
            new()
            {
                ["ArenaBan:AgentAddresses"] = $" 0X{Agent.ToHex().ToUpper()} ",
                ["ArenaBan:AvatarAddresses"] = $"{Avatar.ToHex().ToUpper()}, 0x{other.ToHex()}",
            }
        );

        Assert.False(banList.IsEmpty);
        Assert.True(banList.IsAgentBanned(Agent));
        Assert.True(banList.IsAvatarBanned(Avatar));
        Assert.True(banList.IsAvatarBanned(other));
        Assert.Equal([Agent], banList.AgentAddresses);
        Assert.Equal([Avatar, other], banList.AvatarAddresses);
    }

    [Fact]
    public void ConfigurationArray_IsRead()
    {
        var other = new PrivateKey().Address;
        var banList = FromConfig(
            new()
            {
                ["ArenaBan:AvatarAddresses:0"] = Avatar.ToString(),
                ["ArenaBan:AvatarAddresses:1"] = other.ToHex(),
            }
        );

        Assert.True(banList.IsAvatarBanned(Avatar));
        Assert.True(banList.IsAvatarBanned(other));
    }

    [Fact]
    public void BannedAgent_BansAllItsAvatarSlots()
    {
        var banList = FromConfig(new() { ["ArenaBan:AgentAddresses"] = Agent.ToString() });

        for (var slot = 0; slot < 3; slot++)
        {
            Assert.True(banList.IsAvatarBanned(AvatarOf(Agent, slot)));
        }

        Assert.False(banList.IsAvatarBanned(AvatarOf(Agent, 3)));
        Assert.False(banList.IsAvatarBanned(AvatarOf(new PrivateKey().Address, 0)));
        Assert.Empty(banList.AvatarAddresses);
    }

    [Fact]
    public void BannedAvatar_DoesNotBanItsAgent()
    {
        var avatar = AvatarOf(Agent, 0);
        var banList = FromConfig(new() { ["ArenaBan:AvatarAddresses"] = avatar.ToString() });

        Assert.True(banList.IsAvatarBanned(avatar));
        Assert.False(banList.IsAgentBanned(Agent));
        Assert.False(banList.IsAvatarBanned(AvatarOf(Agent, 1)));
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("0x1234")]
    [InlineData("zz00000000000000000000000000000000000000")]
    public void InvalidEntry_Throws(string entry)
    {
        var exception = Assert.Throws<FormatException>(() =>
            FromConfig(
                new() { ["ArenaBan:AgentAddresses"] = $"{Agent}, {entry}" }
            )
        );
        Assert.Contains("ArenaBan:AgentAddresses", exception.Message);
    }

    [Fact]
    public void FindBanned_NamesTheBannedAddress()
    {
        var banList = new ArenaBanList([Agent], [Avatar]);
        var someone = new PrivateKey().Address;

        Assert.Equal($"agent {Agent}", banList.FindBanned([someone, Agent], [Avatar]));
        Assert.Equal($"avatar {Avatar}", banList.FindBanned([someone, null], [null, Avatar]));
        Assert.Equal(
            $"avatar {AvatarOf(Agent, 2)}",
            banList.FindBanned([], [AvatarOf(Agent, 2)])
        );
        Assert.Null(banList.FindBanned([someone], [AvatarOf(someone, 0)]));
    }
}
