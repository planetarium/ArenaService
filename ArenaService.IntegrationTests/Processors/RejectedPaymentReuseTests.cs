using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// A payment tx whose claim by the payer was rejected stays tied to that claim: it cannot buy
/// tickets later, so the rejected claim is the only one that may be refunded.
/// </summary>
public class RejectedPaymentReuseTests : TicketPurchaseTestBase
{
    public RejectedPaymentReuseTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_InsufficientPaymentThenClaimForMoreTickets_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        // Pays for two tickets (1 + 1.1), first claimed for one.
        var txId = AddPayment(agent, 2.1m);

        var rejected = await AddBattleLogAsync(avatar, txId, count: 1);
        await RunBattleAsync(rejected);
        var reclaim = await AddBattleLogAsync(avatar, txId, count: 2);
        await RunBattleAsync(reclaim);

        Assert.Equal(
            PurchaseStatus.INSUFFICIENT_PAYMENT,
            (await GetBattleLogAsync(rejected)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(reclaim)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));

        var used = await GetUsedTxAsync(txId);
        Assert.NotNull(used);
        Assert.Equal(PurchaseStatus.INSUFFICIENT_PAYMENT, used.Outcome);
        Assert.Equal(TicketPurchaseType.BATTLE, used.TicketType);
        Assert.Equal(rejected, used.PurchaseLogId);
    }

    [Fact]
    public async Task Battle_OverTheLimitThenClaimForFewerTickets_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);

        var rejected = await AddBattleLogAsync(avatar, txId, count: 9);
        await RunBattleAsync(rejected);
        var reclaim = await AddBattleLogAsync(avatar, txId, count: 1);
        await RunBattleAsync(reclaim);

        Assert.Equal(
            PurchaseStatus.NO_REMAINING_PURCHASE_COUNT,
            (await GetBattleLogAsync(rejected)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(reclaim)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
        Assert.Equal(
            PurchaseStatus.NO_REMAINING_PURCHASE_COUNT,
            (await GetUsedTxAsync(txId))!.Outcome
        );
    }

    [Fact]
    public async Task Refresh_NoRemainingThenClaimInTheNextRound_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        await SetRefreshTicketsPurchasedAsync(avatar, 5);
        var txId = AddPayment(agent, 1m);

        var rejected = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(rejected);
        var nextRound = await AddRefreshLogAsync(avatar, txId, roundId: NextRound.Id);
        await RunRefreshAsync(nextRound);

        Assert.Equal(
            PurchaseStatus.NO_REMAINING_PURCHASE_COUNT,
            (await GetRefreshLogAsync(rejected)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetRefreshLogAsync(nextRound)).PurchaseStatus
        );
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar, NextRound.Id));
        Assert.Equal(5, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_OtherCurrencyThenBattleClaim_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(agent, TransferAction(agent, FungibleAssetValue.Parse(Mead, "1")));

        var rejected = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(rejected);
        var battle = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(battle);

        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(battle)).PurchaseStatus
        );
        Assert.Equal(TicketPurchaseType.REFRESH, (await GetUsedTxAsync(txId))!.TicketType);
    }

    [Fact]
    public async Task RejectionsBeforeThePayerIsConfirmed_DoNotUseTheTx()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);
        var notToOps = AddTx(
            payer,
            TransferAction(payer, FungibleAssetValue.Parse(Ncg, "1"), new PrivateKey().Address)
        );

        var claim = await AddBattleLogAsync(claimer, txId);
        await RunBattleAsync(claim);
        var wrongRecipient = await AddBattleLogAsync(payerAvatar, notToOps);
        await RunBattleAsync(wrongRecipient);

        Assert.Equal(PurchaseStatus.INVALID_SENDER, (await GetBattleLogAsync(claim)).PurchaseStatus);
        Assert.Null(await GetUsedTxAsync(txId));
        Assert.Equal(
            PurchaseStatus.INVALID_RECIPIENT,
            (await GetBattleLogAsync(wrongRecipient)).PurchaseStatus
        );
        Assert.Null(await GetUsedTxAsync(notToOps));
    }
}
