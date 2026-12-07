using System.Security.Cryptography;
using System.Text;
using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Options;
using ArenaService.Shared.Constants;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Jwt;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using ArenaService.Worker;
using Bencodex.Types;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Runs <see cref="BattleProcessor"/> against a real PostgreSQL database with the battle action
/// tx and its result state on a fake chain. The score only counts when the battle action fights
/// the opponent the battle token was issued for, as the avatar that asked for it.
/// </summary>
public class BattleProcessorTests : TicketPurchaseTestBase
{
    private const string Provider = "PLANETARIUM";
    private const int GroupId = 1;

    private static readonly Address BattleAccountAddress = new(
        "0000000000000000000000000000000000000027"
    );

    private static readonly (string PrivateKey, string PublicKey) Keys = CreateKeys();

    private readonly Mock<IRankingService> _ranking = new();

    public BattleProcessorTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task BattleAgainstTheIssuedOpponent_UpdatesScores()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        var txId = await SendBattleAsync(battleId, agent, me, opponent, token, victory: true);

        var result = await RunAsync(battleId);

        Assert.Equal("success", result);
        Assert.Empty(Tracking.CallbackErrors);
        var battle = await GetBattleAsync(battleId);
        Assert.Equal(BattleStatus.SUCCESS, battle.BattleStatus);
        Assert.Equal(txId, battle.TxId);
        var winScore = OpponentGroupConstants.Groups[GroupId].WinScore;
        Assert.Equal(winScore, battle.MyScoreChange);
        Assert.Equal(-1, battle.OpponentScoreChange);
        Assert.Equal(battleId, battle.AvailableOpponent.SuccessBattleId);
        Assert.Equal(1000 + winScore, await ScoreOfAsync(me));
        Assert.Equal(1000 - 1, await ScoreOfAsync(opponent));
        _ranking.Verify(
            r => r.UpdateScoreAsync(me, Season.Id, Round.RoundIndex + 1, winScore, null),
            Times.Once
        );
        _ranking.Verify(
            r => r.UpdateScoreAsync(opponent, Season.Id, Round.RoundIndex + 1, -1, null),
            Times.Once
        );
    }

    [Fact]
    public async Task BattleAgainstAnotherAvatar_IsInvalidAndScoresNothing()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        // A weak avatar that is not even in the arena, fought with the token of a strong opponent.
        var weakAvatar = AvatarOf(new PrivateKey().Address);
        await SendBattleAsync(battleId, agent, me, weakAvatar, token, victory: true);

        var result = await RunAsync(battleId);

        Assert.Equal("invalid battle", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
    }

    [Fact]
    public async Task BattleOfAnotherAvatarOfTheSameAgent_IsInvalidAndScoresNothing()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        var otherSlot = AvatarOf(agent, 1);
        await SendBattleAsync(
            battleId,
            agent,
            otherSlot,
            opponent,
            token,
            victory: true,
            stateOwner: me
        );

        var result = await RunAsync(battleId);

        Assert.Equal("invalid battle", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
    }

    [Fact]
    public async Task BattleTxSignedBySomeoneElse_IsInvalidAndScoresNothing()
    {
        var (_, me, opponent, battleId, token) = await IssueBattleAsync();
        var thief = new PrivateKey().Address;
        await SendBattleAsync(battleId, thief, me, opponent, token, victory: true);

        var result = await RunAsync(battleId);

        Assert.Equal("invalid battle", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
    }

    [Fact]
    public async Task BattleOfABannedAvatar_IsInvalidAndScoresNothing()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        var txId = await SendBattleAsync(battleId, agent, me, opponent, token, victory: true);

        var result = await RunAsync(battleId, new ArenaBanList([], [me]));

        Assert.Equal("banned", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
        Assert.Equal(txId, (await GetBattleAsync(battleId)).TxId);
    }

    [Fact]
    public async Task BattleOfABannedAgent_IsInvalidAndScoresNothing()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        await SendBattleAsync(battleId, agent, me, opponent, token, victory: true);

        var result = await RunAsync(battleId, new ArenaBanList([agent], []));

        Assert.Equal("banned", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
    }

    [Fact]
    public async Task BattleAgainstABannedOpponent_IsInvalidAndScoresNothing()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        await SendBattleAsync(battleId, agent, me, opponent, token, victory: true);

        var result = await RunAsync(battleId, new ArenaBanList([], [opponent]));

        Assert.Equal("banned", result);
        await AssertNothingScoredAsync(battleId, me, opponent);
    }

    [Fact]
    public async Task BattleWithAnUnrelatedBan_IsScored()
    {
        var (agent, me, opponent, battleId, token) = await IssueBattleAsync();
        await SendBattleAsync(battleId, agent, me, opponent, token, victory: false);
        var someoneElse = new PrivateKey().Address;

        var result = await RunAsync(
            battleId,
            new ArenaBanList([someoneElse], [AvatarOf(new PrivateKey().Address)])
        );

        Assert.Equal("success", result);
        Assert.Equal(BattleStatus.SUCCESS, (await GetBattleAsync(battleId)).BattleStatus);
    }

    private async Task<(
        Address Agent,
        Address Me,
        Address Opponent,
        int BattleId,
        string Token
    )> IssueBattleAsync()
    {
        var agent = new PrivateKey().Address;
        var me = await JoinAsync(agent);
        var opponent = await JoinAsync(new PrivateKey().Address);

        await using var context = CreateContext();
        var availableOpponent = new AvailableOpponent
        {
            AvatarAddress = me,
            SeasonId = Season.Id,
            RoundId = Round.Id,
            OpponentAvatarAddress = opponent,
            GroupId = GroupId,
        };
        context.AvailableOpponents.Add(availableOpponent);
        await context.SaveChangesAsync();

        var battle = await new BattleRepository(
            context,
            new BattleTokenGenerator(Keys.PrivateKey)
        ).AddBattleAsync(me, Season.Id, Round.Id, availableOpponent.Id);
        return (agent, me, opponent, battle.Id, battle.Token);
    }

    /// <summary>
    /// Puts a battle action tx on the fake chain with its result stored at
    /// <paramref name="stateOwner"/> (default <paramref name="myAvatar"/>), as lib9c stores it
    /// under the action's own avatar, and links the tx to the battle as the tracker does.
    /// </summary>
    private async Task<TxId> SendBattleAsync(
        int battleId,
        Address signer,
        Address myAvatar,
        Address enemyAvatar,
        string token,
        bool victory,
        Address? stateOwner = null
    )
    {
        var txId = AddTx(signer, BattleAction(myAvatar, enemyAvatar, token));
        var account = BattleAccountAddress.Derive(Provider);
        var address = (stateOwner ?? myAvatar).Derive(txId.ToString());
        ChainStates[(account.ToHex().ToLower(), address.ToHex().ToLower())] = List
            .Empty.Add(victory)
            .Add(10200000)
            .Add(250)
            .Add(123456);

        await using var context = CreateContext();
        await new BattleRepository(context, new BattleTokenGenerator(Keys.PrivateKey)).UpdateBattle(
            battleId,
            b => b.TxId = txId
        );
        return txId;
    }

    private static IValue BattleAction(Address myAvatar, Address enemyAvatar, string token) =>
        Dictionary
            .Empty.Add("type_id", "battle")
            .Add(
                "values",
                Dictionary
                    .Empty.Add("maa", myAvatar.Bencoded)
                    .Add("eaa", enemyAvatar.Bencoded)
                    .Add("m", token)
                    .Add("arp", Provider)
                    .Add("cha", false)
                    .Add("cs", List.Empty)
                    .Add("es", List.Empty)
            );

    private async Task<string> RunAsync(int battleId, ArenaBanList? banList = null)
    {
        await using var context = CreateContext();
        var processor = new BattleProcessor(
            NullLogger<BattleProcessor>.Instance,
            CreateHeadlessClient(),
            new BattleRepository(context, new BattleTokenGenerator(Keys.PrivateKey)),
            new UserRepository(context),
            _ranking.Object,
            new MedalRepository(context),
            new AvailableOpponentRepository(context),
            new TicketRepository(context),
            Tracking,
            new ParticipantRepository(context),
            Microsoft.Extensions.Options.Options.Create(
                new OpsConfigOptions
                {
                    JwtSecretKey = Keys.PrivateKey,
                    JwtPublicKey = Keys.PublicKey,
                    RecipientAddress = OpsAddress.ToHex(),
                    ArenaProviderName = Provider,
                    HangfireUsername = "",
                    HangfirePassword = "",
                }
            ),
            context,
            banList
        );
        return await processor.ProcessAsync(battleId);
    }

    private async Task AssertNothingScoredAsync(int battleId, Address me, Address opponent)
    {
        Assert.Empty(Tracking.CallbackErrors);
        var battle = await GetBattleAsync(battleId);
        Assert.Equal(BattleStatus.INVALID_BATTLE, battle.BattleStatus);
        Assert.Null(battle.MyScoreChange);
        Assert.Null(battle.OpponentScoreChange);
        Assert.Null(battle.AvailableOpponent.SuccessBattleId);
        Assert.Equal(1000, await ScoreOfAsync(me));
        Assert.Equal(1000, await ScoreOfAsync(opponent));
        Assert.Equal(0, await BattleTicketsUsedAsync(me));
        _ranking.Verify(
            r =>
                r.UpdateScoreAsync(
                    It.IsAny<Address>(),
                    It.IsAny<int>(),
                    It.IsAny<int>(),
                    It.IsAny<int>(),
                    It.IsAny<int?>()
                ),
            Times.Never
        );

        await using var context = CreateContext();
        Assert.False(await context.Medals.AnyAsync(m => m.AvatarAddress == me));
    }

    private async Task<Battle> GetBattleAsync(int battleId)
    {
        await using var context = CreateContext();
        return await context
            .Battles.AsNoTracking()
            .Include(b => b.AvailableOpponent)
            .SingleAsync(b => b.Id == battleId);
    }

    private async Task<int> ScoreOfAsync(Address avatar)
    {
        await using var context = CreateContext();
        return (
            await context
                .Participants.AsNoTracking()
                .SingleAsync(p => p.SeasonId == Season.Id && p.AvatarAddress == avatar)
        ).Score;
    }

    private async Task<int> BattleTicketsUsedAsync(Address avatar)
    {
        await using var context = CreateContext();
        var round = await context
            .BattleTicketStatusesPerRound.AsNoTracking()
            .SingleOrDefaultAsync(s => s.RoundId == Round.Id && s.AvatarAddress == avatar);
        return round?.UsedCount ?? 0;
    }

    private static (string PrivateKey, string PublicKey) CreateKeys()
    {
        using var rsa = RSA.Create(2048);
        return (
            Convert.ToBase64String(Encoding.UTF8.GetBytes(rsa.ExportRSAPrivateKeyPem())),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(rsa.ExportSubjectPublicKeyInfoPem()))
        );
    }
}
