using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Microsoft.EntityFrameworkCore;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Which failed purchases the back office lists for review, e.g. for a refund.
/// </summary>
public class ReviewQueueTests : TicketPurchaseTestBase
{
    public ReviewQueueTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task EarlierFailuresOfOneTx_AreListedOnce_TheEarliest()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var start = DateTime.UtcNow.AddDays(-1);

        // Failed logs from before the used-tx table, without a record of their own.
        var earliest = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.NO_REMAINING_PURCHASE_COUNT
        );
        var later = await AddRefreshLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.DUPLICATE_TRANSACTION
        );
        var latest = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.INSUFFICIENT_PAYMENT
        );
        await SetCreatedAtAsync(start, battle: earliest);
        await SetCreatedAtAsync(start.AddMinutes(1), refresh: later);
        await SetCreatedAtAsync(start.AddMinutes(2), battle: latest);

        Assert.Equal(new[] { earliest }, await BattleQueueAsync());
        Assert.Empty(await RefreshQueueAsync());
    }

    [Fact]
    public async Task EarlierFailuresOfOneTx_RefreshFirst_IsListed()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var start = DateTime.UtcNow.AddDays(-1);
        var battle = await AddBattleLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.INSUFFICIENT_PAYMENT
        );
        var refresh = await AddRefreshLogAsync(
            avatar,
            txId,
            status: PurchaseStatus.NO_REMAINING_PURCHASE_COUNT
        );
        await SetCreatedAtAsync(start.AddMinutes(1), battle: battle);
        await SetCreatedAtAsync(start, refresh: refresh);

        Assert.Empty(await BattleQueueAsync());
        Assert.Equal(new[] { refresh }, await RefreshQueueAsync());
    }

    [Fact]
    public async Task InvalidRecipient_IsNotListed()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(
            agent,
            TransferAction(agent, FungibleAssetValue.Parse(Ncg, "1"), new PrivateKey().Address)
        );
        var logId = await AddBattleLogAsync(avatar, txId);

        await RunBattleAsync(logId);

        Assert.Equal(
            PurchaseStatus.INVALID_RECIPIENT,
            (await GetBattleLogAsync(logId)).PurchaseStatus
        );
        Assert.Empty(await BattleQueueAsync());
    }

    private async Task SetCreatedAtAsync(DateTime at, int? battle = null, int? refresh = null)
    {
        await using var context = CreateContext();
        if (battle is { } battleId)
        {
            await context
                .BattleTicketPurchaseLogs.Where(l => l.Id == battleId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, at));
        }

        if (refresh is { } refreshId)
        {
            await context
                .RefreshTicketPurchaseLogs.Where(l => l.Id == refreshId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, at));
        }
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
