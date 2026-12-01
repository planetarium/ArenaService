using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Marking a purchase as reviewed, which is how the back office records a refund, ties the
/// payment to that purchase.
/// </summary>
public class RefundReviewTests : TicketPurchaseTestBase
{
    public RefundReviewTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task ReviewedEarlierFailure_CannotBuyTicketsAfterwards()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        // A failed log from before the used-tx table, without a record of its own.
        var earlier = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.NO_REMAINING_PURCHASE_COUNT
        );

        Assert.Equal(
            TicketPurchaseReviewResult.Reviewed,
            await ReviewAsync(TicketPurchaseType.BATTLE, earlier)
        );
        var reclaim = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(reclaim);

        Assert.True((await GetBattleLogAsync(earlier)).Reviewed);
        var used = await GetUsedTxAsync(txId);
        Assert.Equal(TicketPurchaseType.BATTLE, used!.TicketType);
        Assert.Equal(earlier, used.PurchaseLogId);
        Assert.Equal(PurchaseStatus.NO_REMAINING_PURCHASE_COUNT, used.Outcome);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetRefreshLogAsync(reclaim)).PurchaseStatus
        );
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task SecondEarlierFailureOfTheSameTx_CannotBeReviewed()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var first = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.NO_REMAINING_PURCHASE_COUNT
        );
        var second = await AddRefreshLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.DUPLICATE_TRANSACTION
        );

        Assert.Equal(
            TicketPurchaseReviewResult.Reviewed,
            await ReviewAsync(TicketPurchaseType.BATTLE, first)
        );
        Assert.Equal(
            TicketPurchaseReviewResult.TxSettledByAnotherPurchase,
            await ReviewAsync(TicketPurchaseType.REFRESH, second)
        );

        Assert.Null((await GetRefreshLogAsync(second)).Reviewed);
        await using var context = CreateContext();
        var repository = new TicketRepository(context);
        Assert.Empty(await repository.GetUnReviewedBattleTicketPurchasesAsync());
        Assert.Empty(await repository.GetUnReviewedRefreshTicketPurchasesAsync());
    }

    [Fact]
    public async Task DuplicateOfAGrantedTx_CannotBeReviewed()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var granted = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(granted);
        var duplicate = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(duplicate);

        Assert.Equal(
            TicketPurchaseReviewResult.TxBoughtTickets,
            await ReviewAsync(TicketPurchaseType.REFRESH, duplicate)
        );
        Assert.Null((await GetRefreshLogAsync(duplicate)).Reviewed);
    }

    [Fact]
    public async Task EarlierFailureOfATxWithASuccessfulLog_CannotBeReviewed()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        await AddRefreshLogAsync(avatar, txId, status: PurchaseStatus.SUCCESS);
        var failed = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.INSUFFICIENT_PAYMENT
        );

        Assert.Equal(
            TicketPurchaseReviewResult.TxBoughtTickets,
            await ReviewAsync(TicketPurchaseType.BATTLE, failed)
        );
        Assert.Null(await GetUsedTxAsync(txId));
    }

    [Fact]
    public async Task ReviewingAClaimBySomeoneElse_DoesNotReserveTheTx()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);
        var claim = await AddBattleLogAsync(claimer, txId);
        await RunBattleAsync(claim);

        Assert.Equal(
            TicketPurchaseReviewResult.Reviewed,
            await ReviewAsync(TicketPurchaseType.BATTLE, claim)
        );
        Assert.Null(await GetUsedTxAsync(txId));
        var payerLog = await AddBattleLogAsync(payerAvatar, txId);
        await RunBattleAsync(payerLog);
        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(payerLog)).PurchaseStatus);
    }

    [Fact]
    public async Task UnknownLog_IsNotFound()
    {
        Assert.Equal(
            TicketPurchaseReviewResult.NotFound,
            await ReviewAsync(TicketPurchaseType.REFRESH, 987654)
        );
    }

    private async Task<TicketPurchaseReviewResult> ReviewAsync(TicketPurchaseType type, int id)
    {
        await using var context = CreateContext();
        return await new TicketRepository(context).MarkTicketPurchaseReviewedAsync(type, id);
    }
}
