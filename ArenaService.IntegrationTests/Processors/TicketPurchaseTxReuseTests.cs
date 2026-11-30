using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// How often a payment tx can be redeemed, and by whom.
/// </summary>
public class TicketPurchaseTxReuseTests : TicketPurchaseTestBase
{
    public TicketPurchaseTxReuseTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_RejectedClaimByAnotherAgent_DoesNotBlockThePayer()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);

        var claimerLog = await AddBattleLogAsync(claimer, txId);
        await RunBattleAsync(claimerLog);
        var payerLog = await AddBattleLogAsync(payerAvatar, txId);
        await RunBattleAsync(payerLog);

        Assert.Equal(
            PurchaseStatus.INVALID_SENDER,
            (await GetBattleLogAsync(claimerLog)).PurchaseStatus
        );
        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(payerLog)).PurchaseStatus);
        Assert.Equal(0, await BattleTicketsPurchasedAsync(claimer));
        Assert.Equal(1, await BattleTicketsPurchasedAsync(payerAvatar));
    }

    [Fact]
    public async Task Battle_GrantedTx_CannotBeRedeemedAgain()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var otherAvatar = await JoinAsync(agent, slot: 1);
        var txId = AddPayment(agent, 1m);

        var first = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(first);
        var sameAvatar = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(sameAvatar);
        var sameAgent = await AddBattleLogAsync(otherAvatar, txId);
        await RunBattleAsync(sameAgent);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(first)).PurchaseStatus);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(sameAvatar)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(sameAgent)).PurchaseStatus
        );
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
        Assert.Equal(0, await BattleTicketsPurchasedAsync(otherAvatar));
    }

    [Fact]
    public async Task TxGrantedForBattle_CannotBuyRefreshTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);

        var battleLog = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(battleLog);
        var refreshLog = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(refreshLog);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(battleLog)).PurchaseStatus);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetRefreshLogAsync(refreshLog)).PurchaseStatus
        );
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task TxGrantedForRefresh_CannotBuyBattleTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);

        var refreshLog = await AddRefreshLogAsync(avatar, txId);
        await RunRefreshAsync(refreshLog);
        var battleLog = await AddBattleLogAsync(avatar, txId);
        await RunBattleAsync(battleLog);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetRefreshLogAsync(refreshLog)).PurchaseStatus);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(battleLog)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }
}
