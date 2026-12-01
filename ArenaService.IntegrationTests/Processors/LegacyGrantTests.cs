using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// A tx that bought tickets without a used-tx record, e.g. through an older version still
/// running after the migration, cannot buy tickets again.
/// </summary>
public class LegacyGrantTests : TicketPurchaseTestBase
{
    public LegacyGrantTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_TxWithASuccessfulBattleLog_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var legacy = await AddBattleLogAsync(avatar, txId, status: PurchaseStatus.SUCCESS);

        var claim = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(claim);

        var log = await GetBattleLogAsync(claim);
        Assert.Equal(PurchaseStatus.DUPLICATE_TRANSACTION, log.PurchaseStatus);
        Assert.Equal(
            $"DuplicateTransaction: tx already used by BATTLE purchase log {legacy} (SUCCESS)",
            log.ExceptionNames
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
        Assert.Null(await GetUsedTxAsync(txId));
    }

    [Fact]
    public async Task Battle_TxWithASuccessfulRefreshLog_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        await AddRefreshLogAsync(avatar, txId, status: PurchaseStatus.SUCCESS);

        var claim = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(claim);

        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(claim)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_TxWithASuccessfulBattleLog_IsDuplicate()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        await AddBattleLogAsync(avatar, txId, status: PurchaseStatus.SUCCESS);

        var claim = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(claim);

        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetRefreshLogAsync(claim)).PurchaseStatus
        );
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }
}
