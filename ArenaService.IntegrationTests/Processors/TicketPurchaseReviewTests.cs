using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// What a rejected purchase leaves for the back office review queue.
/// </summary>
public class TicketPurchaseReviewTests : TicketPurchaseTestBase
{
    public TicketPurchaseReviewTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task OtherCurrency_RecordsTheCurrency()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(agent, TransferAction(agent, FungibleAssetValue.Parse(Mead, "1")));
        var logId = await AddBattleLogAsync(avatar, txId);

        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.INSUFFICIENT_PAYMENT, log.PurchaseStatus);
        Assert.StartsWith("InvalidCurrency: ", log.ExceptionNames);
        Assert.Contains(Mead.ToString(), log.ExceptionNames);
        Assert.Contains(Ncg.ToString(), log.ExceptionNames);
    }

    [Fact]
    public async Task WrongAmount_RecordsPaidAndRequiredAmounts()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddRefreshLogAsync(avatar, AddPayment(agent, 0.5m));

        await RunRefreshAsync(logId);

        var log = await GetRefreshLogAsync(logId);
        Assert.Equal(PurchaseStatus.INSUFFICIENT_PAYMENT, log.PurchaseStatus);
        Assert.StartsWith("InsufficientPayment: ", log.ExceptionNames);
        Assert.Contains("paid 0.5 NCG", log.ExceptionNames);
        Assert.Contains("required 1 ", log.ExceptionNames);
    }

    [Fact]
    public async Task InvalidSender_RecordsSignerAndSender()
    {
        var payer = new PrivateKey().Address;
        var claimer = await JoinAsync(new PrivateKey().Address);
        var logId = await AddBattleLogAsync(claimer, AddPayment(payer, 1m));

        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.INVALID_SENDER, log.PurchaseStatus);
        Assert.StartsWith("InvalidSender: ", log.ExceptionNames);
        Assert.Contains(payer.ToString(), log.ExceptionNames);
    }

    [Fact]
    public async Task InvalidRecipient_RecordsTheRecipient()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var elsewhere = new PrivateKey().Address;
        var txId = AddTx(
            agent,
            TransferAction(agent, FungibleAssetValue.Parse(Ncg, "1"), elsewhere)
        );
        var logId = await AddBattleLogAsync(avatar, txId);

        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.INVALID_RECIPIENT, log.PurchaseStatus);
        Assert.Equal($"InvalidRecipient: sent to {elsewhere}", log.ExceptionNames);
    }

    [Fact]
    public async Task Duplicate_RecordsThePurchaseThatRedeemedTheTx()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var granted = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(granted);

        var again = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(again);

        var log = await GetRefreshLogAsync(again);
        Assert.Equal(PurchaseStatus.DUPLICATE_TRANSACTION, log.PurchaseStatus);
        Assert.Equal(
            $"DuplicateTransaction: tx already used by BATTLE purchase log {granted} (SUCCESS)",
            log.ExceptionNames
        );
    }

    [Fact]
    public async Task ReviewQueue_LeavesOutClaimsByAnotherSigner()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);
        var underpaid = AddPayment(payer, 0.5m);

        var battleClaim = await AddBattleLogAsync(claimer, txId);
        var refreshClaim = await AddRefreshLogAsync(claimer, txId);
        var granted = await AddBattleLogAsync(payerAvatar, txId);
        var duplicate = await AddRefreshLogAsync(payerAvatar, txId);
        var insufficient = await AddBattleLogAsync(payerAvatar, underpaid);
        var inFlight = await AddBattleLogAsync(payerAvatar, AddPayment(payer, 1m));
        foreach (var id in new[] { battleClaim, granted, insufficient })
        {
            await RunBattleAsync(id);
        }

        foreach (var id in new[] { refreshClaim, duplicate })
        {
            await RunRefreshAsync(id);
        }

        await using var context = CreateContext();
        var repository = new TicketRepository(context);
        var battleQueue = (await repository.GetUnReviewedBattleTicketPurchasesAsync())
            .Select(l => l.Id)
            .ToList();
        var refreshQueue = (await repository.GetUnReviewedRefreshTicketPurchasesAsync())
            .Select(l => l.Id)
            .ToList();

        Assert.Equal(new[] { insufficient }, battleQueue);
        // The duplicate's tx bought tickets through another log: nothing to refund.
        Assert.Empty(refreshQueue);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetRefreshLogAsync(duplicate)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.INVALID_SENDER,
            (await GetBattleLogAsync(battleClaim)).PurchaseStatus
        );
        Assert.Equal(PurchaseStatus.PENDING, (await GetBattleLogAsync(inFlight)).PurchaseStatus);
    }

    [Fact]
    public async Task ReviewQueue_KeepsOnlyTheClaimThatSettledTheTx()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 2.1m);

        // Rejected for the amount, which ties the tx to this claim; claimed again for the
        // right number of tickets, which is then a duplicate.
        var rejected = await AddBattleLogAsync(avatar, txId, count: 1);
        await RunBattleAsync(rejected);
        var reclaim = await AddBattleLogAsync(avatar, txId, count: 2);
        await RunBattleAsync(reclaim);

        Assert.Equal(new[] { rejected }, await BattleQueueAsync());
    }

    [Fact]
    public async Task ReviewQueue_LeavesOutEarlierFailuresWhoseTxLaterBoughtTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var redeemed = AddPayment(agent, 1m);
        var neverRedeemed = AddPayment(agent, 1m);

        // Failed logs from before the used-tx table, without a record of their own.
        await AddBattleLogAsync(
            avatar,
            redeemed,
            status: PurchaseStatus.DUPLICATE_TRANSACTION
        );
        var stillBlocked = await AddRefreshLogAsync(
            avatar,
            neverRedeemed,
            status: PurchaseStatus.DUPLICATE_TRANSACTION
        );
        var retry = await AddRefreshLogAsync(avatar, redeemed);
        await RunRefreshAsync(retry);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetRefreshLogAsync(retry)).PurchaseStatus);
        Assert.Empty(await BattleQueueAsync());
        Assert.Equal(new[] { stillBlocked }, await RefreshQueueAsync());
    }

    private async Task<List<int>> BattleQueueAsync()
    {
        await using var context = CreateContext();
        return (await new TicketRepository(context).GetUnReviewedBattleTicketPurchasesAsync())
            .Select(l => l.Id)
            .ToList();
    }

    private async Task<List<int>> RefreshQueueAsync()
    {
        await using var context = CreateContext();
        return (await new TicketRepository(context).GetUnReviewedRefreshTicketPurchasesAsync())
            .Select(l => l.Id)
            .ToList();
    }
}
