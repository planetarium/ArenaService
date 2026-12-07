using System.Globalization;
using ArenaService.Client;
using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Options;
using ArenaService.Services;
using ArenaService.Shared.Constants;
using ArenaService.Shared.Data;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.BattleTicket;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Models.RefreshTicket;
using ArenaService.Shared.Repositories;
using ArenaService.Worker;
using Bencodex;
using Bencodex.Types;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StrawberryShake;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Runs the ticket purchase processors against a real PostgreSQL database, with the headless
/// node, the tx tracker and the gold currency lookup replaced by fakes.
/// </summary>
[Collection(PostgresCollection.Name)]
public abstract class TicketPurchaseTestBase : IAsyncLifetime
{
#pragma warning disable CS0618 // Currency.Legacy is how lib9c defines NCG and Mead.
    protected static readonly Currency Ncg = Currency.Legacy(
        "NCG",
        2,
        new Address("47d082a115c63e7b58b1532d20e631538eafadde")
    );
    protected static readonly Currency Mead = Currency.Legacy("Mead", 18, null);
#pragma warning restore CS0618

    protected static readonly Address OpsAddress = new PrivateKey().Address;

    protected const int DefaultBattleTickets = 8;
    protected const int DefaultRefreshTickets = 2;

    private static readonly Codec Codec = new();

    private readonly PostgresTestFixture _fixture;
    private readonly Dictionary<TxId, (string? Signer, IReadOnlyList<IValue> Actions)> _txs =
        new();
    private DbContextOptions<ArenaDbContext> _options = null!;

    protected TicketPurchaseTestBase(PostgresTestFixture fixture)
    {
        _fixture = fixture;
        GoldCurrency.Setup(p => p.GetGoldCurrencyAsync()).ReturnsAsync(Ncg);
    }

    protected Mock<IGoldCurrencyProvider> GoldCurrency { get; } = new();

    protected FakeTxTrackingService Tracking { get; } = new();

    /// <summary>
    /// Awaited by a purchase job when it loads the season, after it loaded its purchase log
    /// and before it writes TRACKING.
    /// </summary>
    protected Func<Task>? BeforeSeasonLoad { get; set; }

    protected Season Season { get; private set; } = null!;

    protected Round Round { get; private set; } = null!;

    /// <summary>The round after <see cref="Round"/>.</summary>
    protected Round NextRound { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _options = PostgresTestFixture.CreateOptions(await _fixture.CreateDatabaseAsync());

        await using var context = CreateContext();
        var battlePolicy = new BattleTicketPolicy
        {
            Name = "battle",
            DefaultTicketsPerRound = DefaultBattleTickets,
            MaxPurchasableTicketsPerRound = 8,
            MaxPurchasableTicketsPerSeason = 40,
            PurchasePrices = Enumerable.Range(0, 40).Select(i => 1m + i * 0.1m).ToList(),
        };
        var refreshPolicy = new RefreshTicketPolicy
        {
            Name = "refresh",
            DefaultTicketsPerRound = DefaultRefreshTickets,
            MaxPurchasableTicketsPerRound = 5,
            PurchasePrices = Enumerable.Range(0, 5).Select(i => 1m + i).ToList(),
        };
        Season = new Season
        {
            StartBlock = 1,
            EndBlock = 1_000_000,
            ArenaType = ArenaType.SEASON,
            RoundInterval = 100,
            RequiredMedalCount = 0,
            TotalPrize = 0,
            BattleTicketPolicy = battlePolicy,
            RefreshTicketPolicy = refreshPolicy,
        };
        Round = new Round
        {
            Season = Season,
            StartBlock = 1,
            EndBlock = 100,
            RoundIndex = 1,
        };
        NextRound = new Round
        {
            Season = Season,
            StartBlock = 101,
            EndBlock = 200,
            RoundIndex = 2,
        };
        context.AddRange(Season, Round, NextRound);
        await context.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    protected ArenaDbContext CreateContext() => PostgresTestFixture.CreateContext(_options);

    protected static Address AvatarOf(Address agent, int slot = 0) =>
        agent.Derive($"avatar-state-{slot}");

    /// <summary>Registers an agent's avatar as a participant of the season.</summary>
    protected async Task<Address> JoinAsync(Address agent, int slot = 0)
    {
        var avatar = AvatarOf(agent, slot);
        await using var context = CreateContext();
        context.Users.Add(
            new User
            {
                AvatarAddress = avatar,
                AgentAddress = agent,
                NameWithHash = $"avatar#{avatar.ToHex()[..4]}",
                PortraitId = 1,
                Cp = 1,
                Level = 1,
            }
        );
        context.Participants.Add(new Participant { AvatarAddress = avatar, SeasonId = Season.Id });
        await context.SaveChangesAsync();
        return avatar;
    }

    protected static IValue TransferAction(
        Address sender,
        FungibleAssetValue amount,
        Address? recipient = null
    ) =>
        Dictionary
            .Empty.Add("type_id", "transfer_asset5")
            .Add(
                "values",
                Dictionary
                    .Empty.Add("sender", sender.Bencoded)
                    .Add("recipient", (recipient ?? OpsAddress).Bencoded)
                    .Add("amount", amount.Serialize())
            );

    /// <summary>Puts a successful tx on the fake chain and returns its id.</summary>
    protected TxId AddTx(Address? signer, params IValue[] actions)
    {
        var txId = new TxId(TestUtils.GetRandomBytes(TxId.Size));
        _txs[txId] = (signer?.ToHex(), actions);
        return txId;
    }

    /// <summary>A tx in which <paramref name="agent"/> pays <paramref name="amount"/> NCG.</summary>
    protected TxId AddPayment(Address agent, decimal amount) =>
        AddTx(agent, TransferAction(agent, FungibleAssetValue.Parse(Ncg, amount.ToString(CultureInfo.InvariantCulture))));

    protected async Task<int> AddBattleLogAsync(
        Address avatar,
        TxId txId,
        int count = 1,
        PurchaseStatus status = PurchaseStatus.PENDING,
        int? roundId = null
    )
    {
        await using var context = CreateContext();
        var log = new BattleTicketPurchaseLog
        {
            AvatarAddress = avatar,
            SeasonId = Season.Id,
            RoundId = roundId ?? Round.Id,
            TxId = txId,
            PurchaseCount = count,
            PurchaseStatus = status,
        };
        context.BattleTicketPurchaseLogs.Add(log);
        await context.SaveChangesAsync();
        return log.Id;
    }

    protected async Task<int> AddRefreshLogAsync(
        Address avatar,
        TxId txId,
        int count = 1,
        PurchaseStatus status = PurchaseStatus.PENDING,
        int? roundId = null
    )
    {
        await using var context = CreateContext();
        var log = new RefreshTicketPurchaseLog
        {
            AvatarAddress = avatar,
            SeasonId = Season.Id,
            RoundId = roundId ?? Round.Id,
            TxId = txId,
            PurchaseCount = count,
            PurchaseStatus = status,
        };
        context.RefreshTicketPurchaseLogs.Add(log);
        await context.SaveChangesAsync();
        return log.Id;
    }

    /// <summary>Runs one purchase job with its own DbContext, as a Hangfire job does.</summary>
    protected async Task<string> RunBattleAsync(int purchaseLogId)
    {
        await using var context = CreateContext();
        var processor = new PurchaseBattleTicketProcessor(
            NullLogger<PurchaseBattleTicketProcessor>.Instance,
            CreateHeadlessClient(),
            new TicketRepository(context),
            CreateSeasonRepository(context),
            Tracking,
            GoldCurrency.Object,
            Microsoft.Extensions.Options.Options.Create(CreateOpsConfig()),
            context
        );
        return await processor.ProcessAsync(purchaseLogId);
    }

    /// <inheritdoc cref="RunBattleAsync"/>
    protected async Task<string> RunRefreshAsync(int purchaseLogId)
    {
        await using var context = CreateContext();
        var processor = new PurchaseRefreshTicketProcessor(
            NullLogger<PurchaseRefreshTicketProcessor>.Instance,
            CreateHeadlessClient(),
            new TicketRepository(context),
            CreateSeasonRepository(context),
            Tracking,
            GoldCurrency.Object,
            Microsoft.Extensions.Options.Options.Create(CreateOpsConfig()),
            context
        );
        return await processor.ProcessAsync(purchaseLogId);
    }

    protected async Task<BattleTicketPurchaseLog> GetBattleLogAsync(int id)
    {
        await using var context = CreateContext();
        return await context.BattleTicketPurchaseLogs.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    protected async Task<RefreshTicketPurchaseLog> GetRefreshLogAsync(int id)
    {
        await using var context = CreateContext();
        return await context.RefreshTicketPurchaseLogs.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    /// <summary>
    /// Battle tickets bought by <paramref name="avatar"/> in this round, or 0 if none.
    /// Also checks that the round and season counters agree.
    /// </summary>
    protected async Task<int> BattleTicketsPurchasedAsync(Address avatar)
    {
        await using var context = CreateContext();
        var round = await context.BattleTicketStatusesPerRound.AsNoTracking()
            .SingleOrDefaultAsync(s => s.RoundId == Round.Id && s.AvatarAddress == avatar);
        var season = await context.BattleTicketStatusesPerSeason.AsNoTracking()
            .SingleOrDefaultAsync(s => s.SeasonId == Season.Id && s.AvatarAddress == avatar);

        Assert.Equal(round?.PurchaseCount ?? 0, season?.PurchaseCount ?? 0);
        if (round is not null)
        {
            Assert.Equal(DefaultBattleTickets + round.PurchaseCount, round.RemainingCount);
        }

        return round?.PurchaseCount ?? 0;
    }

    /// <summary>
    /// Refresh tickets bought by <paramref name="avatar"/> in <paramref name="roundId"/>
    /// (default <see cref="Round"/>), or 0.
    /// </summary>
    protected async Task<int> RefreshTicketsPurchasedAsync(Address avatar, int? roundId = null)
    {
        await using var context = CreateContext();
        var id = roundId ?? Round.Id;
        var round = await context.RefreshTicketStatusesPerRound.AsNoTracking()
            .SingleOrDefaultAsync(s => s.RoundId == id && s.AvatarAddress == avatar);

        if (round is not null)
        {
            Assert.Equal(DefaultRefreshTickets + round.PurchaseCount, round.RemainingCount);
        }

        return round?.PurchaseCount ?? 0;
    }

    /// <summary>Records that <paramref name="avatar"/> already bought refresh tickets.</summary>
    protected async Task SetRefreshTicketsPurchasedAsync(Address avatar, int count)
    {
        await using var context = CreateContext();
        context.RefreshTicketStatusesPerRound.Add(
            new RefreshTicketStatusPerRound
            {
                SeasonId = Season.Id,
                RoundId = Round.Id,
                AvatarAddress = avatar,
                RefreshTicketPolicyId = Season.RefreshTicketPolicyId,
                RemainingCount = DefaultRefreshTickets + count,
                PurchaseCount = count,
            }
        );
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Records that <paramref name="avatar"/> already bought <paramref name="count"/> battle
    /// tickets in this round and <paramref name="seasonCount"/> (default the same) this season.
    /// </summary>
    protected async Task SetBattleTicketsPurchasedAsync(
        Address avatar,
        int count,
        int? seasonCount = null
    )
    {
        await using var context = CreateContext();
        context.BattleTicketStatusesPerRound.Add(
            new BattleTicketStatusPerRound
            {
                SeasonId = Season.Id,
                RoundId = Round.Id,
                AvatarAddress = avatar,
                BattleTicketPolicyId = Season.BattleTicketPolicyId,
                RemainingCount = DefaultBattleTickets + count,
                PurchaseCount = count,
            }
        );
        context.BattleTicketStatusesPerSeason.Add(
            new BattleTicketStatusPerSeason
            {
                SeasonId = Season.Id,
                AvatarAddress = avatar,
                BattleTicketPolicyId = Season.BattleTicketPolicyId,
                PurchaseCount = seasonCount ?? count,
            }
        );
        await context.SaveChangesAsync();
    }

    /// <summary>The used-tx record of <paramref name="txId"/>, or null.</summary>
    protected async Task<UsedTicketPurchaseTx?> GetUsedTxAsync(TxId txId)
    {
        await using var context = CreateContext();
        return await context.UsedTicketPurchaseTxs.AsNoTracking()
            .SingleOrDefaultAsync(u => u.TxId == txId);
    }

    private ISeasonRepository CreateSeasonRepository(ArenaDbContext context)
    {
        var real = new SeasonRepository(context);
        if (BeforeSeasonLoad is not { } hook)
        {
            return real;
        }

        var hooked = new Mock<ISeasonRepository>(MockBehavior.Strict);
        hooked
            .Setup(r =>
                r.GetSeasonAsync(
                    It.IsAny<int>(),
                    It.IsAny<Func<IQueryable<Season>, IQueryable<Season>>?>()
                )
            )
            .Returns(
                async (int id, Func<IQueryable<Season>, IQueryable<Season>>? include) =>
                {
                    await hook();
                    return await real.GetSeasonAsync(id, include);
                }
            );
        return hooked.Object;
    }

    private static OpsConfigOptions CreateOpsConfig() =>
        new()
        {
            JwtSecretKey = "",
            JwtPublicKey = "",
            RecipientAddress = OpsAddress.ToHex(),
            ArenaProviderName = "",
            HangfireUsername = "",
            HangfirePassword = "",
        };

    /// <summary>
    /// States on the fake chain, keyed by lower-case hex account and address, as
    /// <c>GetState</c> is queried.
    /// </summary>
    protected Dictionary<(string Account, string Address), IValue> ChainStates { get; } = new();

    /// <summary>
    /// A headless client that answers <c>GetTx</c> from the txs added with
    /// <see cref="AddTx"/> and <c>GetState</c> from <see cref="ChainStates"/>.
    /// </summary>
    protected IHeadlessClient CreateHeadlessClient()
    {
        var getTx = new Mock<IGetTxQuery>();
        getTx
            .Setup(q => q.ExecuteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (string txId, CancellationToken _) =>
                {
                    var (signer, actions) = _txs[TxId.FromHex(txId)];
                    var tx = new GetTx_Transaction_GetTx_TransactionType(
                        signer!,
                        actions
                            .Select(a =>
                                (IGetTx_Transaction_GetTx_Actions?)
                                    new GetTx_Transaction_GetTx_Actions_Action(
                                        Convert.ToHexString(Codec.Encode(a))
                                    )
                            )
                            .ToList(),
                        ""
                    );
                    var result = new Mock<IOperationResult<IGetTxResult>>();
                    result
                        .SetupGet(r => r.Data)
                        .Returns(
                            new GetTxResult(new GetTx_Transaction_TransactionHeadlessQuery(tx))
                        );
                    return result.Object;
                }
            );

        var getState = new Mock<IGetStateQuery>();
        getState
            .Setup(q =>
                q.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (string account, string address, CancellationToken _) =>
                {
                    var state = ChainStates.TryGetValue((account, address), out var value)
                        ? Convert.ToHexString(Codec.Encode(value))
                        : null;
                    var result = new Mock<IOperationResult<IGetStateResult>>();
                    result.SetupGet(r => r.Data).Returns(new GetStateResult(state));
                    return result.Object;
                }
            );

        var client = new Mock<IHeadlessClient>();
        client.SetupGet(c => c.GetTx).Returns(getTx.Object);
        client.SetupGet(c => c.GetState).Returns(getState.Object);
        return client.Object;
    }
}

/// <summary>
/// Reports every tracked tx as successful. Like <see cref="TxTrackingService"/>, an exception
/// thrown by a callback is swallowed and tracking ends in <c>onTimeout</c>; the real service
/// retries the callback until it times out, which takes a minute.
/// </summary>
public class FakeTxTrackingService : ITxTrackingService
{
    public List<Exception> CallbackErrors { get; } = new();

    /// <summary>Awaited before the status update.</summary>
    public Func<TxId, Task>? BeforeStatusUpdate { get; set; }

    /// <summary>Awaited after the status update and before the success callback.</summary>
    public Func<TxId, Task>? BeforeSuccess { get; set; }

    public async Task TrackTransactionAsync(
        TxId txId,
        Func<ArenaService.Client.TxStatus, Task> onStatusUpdated,
        Func<IGetTransactionResult_Transaction_TransactionResult, Task> onSuccessResponse,
        Func<IGetTransactionResult_Transaction_TransactionResult, Task> onFailureResponse,
        Func<TxId, Task> onTimeout
    )
    {
        try
        {
            if (BeforeStatusUpdate is not null)
            {
                await BeforeStatusUpdate(txId);
            }

            await onStatusUpdated(ArenaService.Client.TxStatus.Success);
            if (BeforeSuccess is not null)
            {
                await BeforeSuccess(txId);
            }

            await onSuccessResponse(
                new Mock<IGetTransactionResult_Transaction_TransactionResult>().Object
            );
            return;
        }
        catch (Exception e)
        {
            lock (CallbackErrors)
            {
                CallbackErrors.Add(e);
            }
        }

        await onTimeout(txId);
    }
}
