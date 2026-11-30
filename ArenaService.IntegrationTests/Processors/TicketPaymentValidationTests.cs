using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Moq;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// What a purchase job grants for a given payment tx.
/// </summary>
public class TicketPaymentValidationTests : TicketPurchaseTestBase
{
    public TicketPaymentValidationTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_ExactNcgPayment_GrantsTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 2.1m), count: 2);

        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.SUCCESS, log.PurchaseStatus);
        Assert.Equal(2.1m, log.AmountPaid);
        Assert.Equal(2, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_ExactNcgPayment_GrantsTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddRefreshLogAsync(avatar, AddPayment(agent, 3m), count: 2);

        await RunRefreshAsync(logId);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetRefreshLogAsync(logId)).PurchaseStatus);
        Assert.Equal(2, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_OtherCurrency_IsInsufficientPayment()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(agent, TransferAction(agent, FungibleAssetValue.Parse(Mead, "1")));
        var logId = await AddBattleLogAsync(avatar, txId);

        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.INSUFFICIENT_PAYMENT, log.PurchaseStatus);
        Assert.Null(log.AmountPaid);
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_OtherCurrency_IsInsufficientPayment()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(agent, TransferAction(agent, new FungibleAssetValue(Mead, 0, 1)));
        var logId = await AddRefreshLogAsync(avatar, txId);

        await RunRefreshAsync(logId);

        Assert.Equal(
            PurchaseStatus.INSUFFICIENT_PAYMENT,
            (await GetRefreshLogAsync(logId)).PurchaseStatus
        );
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_NcgTickerWithOtherMinter_IsInsufficientPayment()
    {
#pragma warning disable CS0618
        var otherNcg = Currency.Legacy("NCG", 2, new PrivateKey().Address);
#pragma warning restore CS0618
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(agent, TransferAction(agent, FungibleAssetValue.Parse(otherNcg, "1")));
        var logId = await AddBattleLogAsync(avatar, txId);

        await RunBattleAsync(logId);

        Assert.Equal(
            PurchaseStatus.INSUFFICIENT_PAYMENT,
            (await GetBattleLogAsync(logId)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_WrongAmount_IsInsufficientPayment()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 0.99m));

        await RunBattleAsync(logId);

        Assert.Equal(
            PurchaseStatus.INSUFFICIENT_PAYMENT,
            (await GetBattleLogAsync(logId)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_OnlyTheFirstTransferIsChecked()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var meadFirst = AddTx(
            agent,
            TransferAction(agent, FungibleAssetValue.Parse(Mead, "1")),
            TransferAction(agent, FungibleAssetValue.Parse(Ncg, "1"))
        );
        var ncgFirst = AddTx(
            agent,
            TransferAction(agent, FungibleAssetValue.Parse(Ncg, "1")),
            TransferAction(agent, FungibleAssetValue.Parse(Mead, "1"))
        );

        var meadFirstLog = await AddBattleLogAsync(avatar, meadFirst);
        await RunBattleAsync(meadFirstLog);
        Assert.Equal(
            PurchaseStatus.INSUFFICIENT_PAYMENT,
            (await GetBattleLogAsync(meadFirstLog)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));

        var ncgFirstLog = await AddBattleLogAsync(avatar, ncgFirst);
        await RunBattleAsync(ncgFirstLog);
        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(ncgFirstLog)).PurchaseStatus);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_TransferToAnotherAddress_IsInvalidRecipient()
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
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_TxSignedByAnotherAgent_IsInvalidSender()
    {
        var payer = new PrivateKey().Address;
        await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var logId = await AddBattleLogAsync(claimer, AddPayment(payer, 1m));

        await RunBattleAsync(logId);

        Assert.Equal(PurchaseStatus.INVALID_SENDER, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(0, await BattleTicketsPurchasedAsync(claimer));
    }

    [Fact]
    public async Task Battle_AnotherAvatarOfTheSigner_GrantsTickets()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent, slot: 2);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 1m));

        await RunBattleAsync(logId);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_SignerMissing_GrantsNothing()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddTx(signer: null, TransferAction(agent, FungibleAssetValue.Parse(Ncg, "1")));
        var logId = await AddBattleLogAsync(avatar, txId);

        await Assert.ThrowsAsync<TimeoutException>(() => RunBattleAsync(logId));

        Assert.NotEmpty(Tracking.CallbackErrors);
        Assert.Equal(PurchaseStatus.TRACKING, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_GoldCurrencyUnavailable_GrantsNothing()
    {
        GoldCurrency
            .Setup(p => p.GetGoldCurrencyAsync())
            .ThrowsAsync(new HttpRequestException("headless is down"));
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 1m));

        await Assert.ThrowsAsync<TimeoutException>(() => RunBattleAsync(logId));

        Assert.IsType<HttpRequestException>(Assert.Single(Tracking.CallbackErrors));
        Assert.Equal(PurchaseStatus.TRACKING, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(0, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_GoldCurrencyUnavailable_GrantsNothing()
    {
        GoldCurrency
            .Setup(p => p.GetGoldCurrencyAsync())
            .ThrowsAsync(new HttpRequestException("headless is down"));
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddRefreshLogAsync(avatar, AddPayment(agent, 1m));

        await Assert.ThrowsAsync<TimeoutException>(() => RunRefreshAsync(logId));

        Assert.Equal(PurchaseStatus.TRACKING, (await GetRefreshLogAsync(logId)).PurchaseStatus);
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }
}
