using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Moq;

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

    [Theory]
    [InlineData(PurchaseStatus.PENDING)]
    [InlineData(PurchaseStatus.TRACKING)]
    public async Task Battle_InFlightClaimByAnotherAgent_DoesNotBlockThePayer(
        PurchaseStatus claimerStatus
    )
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);

        // The claimer's job has not finished when the payer's job runs.
        var battleClaim = await AddBattleLogAsync(claimer, txId, status: claimerStatus);
        var refreshClaim = await AddRefreshLogAsync(claimer, txId, status: claimerStatus);
        var payerLog = await AddBattleLogAsync(payerAvatar, txId);
        await RunBattleAsync(payerLog);
        await RunBattleAsync(battleClaim);
        await RunRefreshAsync(refreshClaim);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(payerLog)).PurchaseStatus);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(payerAvatar));
        Assert.Equal(
            PurchaseStatus.INVALID_SENDER,
            (await GetBattleLogAsync(battleClaim)).PurchaseStatus
        );
        Assert.Equal(
            PurchaseStatus.INVALID_SENDER,
            (await GetRefreshLogAsync(refreshClaim)).PurchaseStatus
        );
        Assert.Equal(0, await BattleTicketsPurchasedAsync(claimer));
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(claimer));
    }

    [Fact]
    public async Task Refresh_InFlightClaimByAnotherAgent_DoesNotBlockThePayer()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);

        await AddBattleLogAsync(claimer, txId, status: PurchaseStatus.TRACKING);
        var payerLog = await AddRefreshLogAsync(payerAvatar, txId);
        await RunRefreshAsync(payerLog);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetRefreshLogAsync(payerLog)).PurchaseStatus);
        Assert.Equal(1, await RefreshTicketsPurchasedAsync(payerAvatar));
    }

    [Fact]
    public async Task Battle_PayerRetriesAfterAnEarlierClaimWasRejected()
    {
        var payer = new PrivateKey().Address;
        var payerAvatar = await JoinAsync(payer);
        var claimer = await JoinAsync(new PrivateKey().Address);
        var txId = AddPayment(payer, 1m);

        // Left behind by an earlier claim: the payer's own claim rejected as a duplicate
        // while someone else's claim of the same tx was in flight.
        await AddBattleLogAsync(claimer, txId, status: PurchaseStatus.TRACKING);
        var rejected = await AddBattleLogAsync(
            payerAvatar,
            txId,
            status: PurchaseStatus.DUPLICATE_TRANSACTION
        );
        var retry = await AddBattleLogAsync(payerAvatar, txId);
        await RunBattleAsync(retry);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(retry)).PurchaseStatus);
        Assert.Equal(
            PurchaseStatus.DUPLICATE_TRANSACTION,
            (await GetBattleLogAsync(rejected)).PurchaseStatus
        );
        Assert.Equal(1, await BattleTicketsPurchasedAsync(payerAvatar));
    }

    [Fact]
    public async Task Battle_RerunOfAGrantedJob_GrantsNothing()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 2.1m), count: 2);

        await RunBattleAsync(logId);
        await RunBattleAsync(logId);
        await RunBattleAsync(logId);

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.SUCCESS, log.PurchaseStatus);
        Assert.Equal(2.1m, log.AmountPaid);
        Assert.Equal(2, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_RerunOfAGrantedJob_GrantsNothing()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddRefreshLogAsync(avatar, AddPayment(agent, 1m));

        await RunRefreshAsync(logId);
        await RunRefreshAsync(logId);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetRefreshLogAsync(logId)).PurchaseStatus);
        Assert.Equal(1, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_RetryAfterATimedOutJob_GrantsOnce()
    {
        GoldCurrency
            .SetupSequence(p => p.GetGoldCurrencyAsync())
            .ThrowsAsync(new HttpRequestException("headless is down"))
            .ReturnsAsync(Ncg)
            .ReturnsAsync(Ncg);
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 1m));

        // Hangfire retries a job that failed with a timeout.
        await Assert.ThrowsAsync<TimeoutException>(() => RunBattleAsync(logId));
        Assert.Equal(PurchaseStatus.TRACKING, (await GetBattleLogAsync(logId)).PurchaseStatus);
        await RunBattleAsync(logId);
        await RunBattleAsync(logId);

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_ConcurrentClaimsOfOneTx_GrantOnce()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var otherAvatar = await JoinAsync(agent, slot: 1);
        var txId = AddPayment(agent, 1m);
        var first = await AddBattleLogAsync(avatar, txId);
        var second = await AddBattleLogAsync(otherAvatar, txId);
        HoldUntilBothJobsAreValidated();

        await Task.WhenAll(RunBattleAsync(first), RunBattleAsync(second));

        var statuses = new[]
        {
            (await GetBattleLogAsync(first)).PurchaseStatus,
            (await GetBattleLogAsync(second)).PurchaseStatus,
        };
        Assert.Contains(PurchaseStatus.SUCCESS, statuses);
        Assert.Contains(PurchaseStatus.DUPLICATE_TRANSACTION, statuses);
        Assert.Equal(
            1,
            await BattleTicketsPurchasedAsync(avatar)
                + await BattleTicketsPurchasedAsync(otherAvatar)
        );
    }

    [Fact]
    public async Task ConcurrentBattleAndRefreshClaimsOfOneTx_GrantOnce()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var txId = AddPayment(agent, 1m);
        var battleLog = await AddBattleLogAsync(avatar, txId);
        var refreshLog = await AddRefreshLogAsync(avatar, txId);
        HoldUntilBothJobsAreValidated();

        await Task.WhenAll(RunBattleAsync(battleLog), RunRefreshAsync(refreshLog));

        var statuses = new[]
        {
            (await GetBattleLogAsync(battleLog)).PurchaseStatus,
            (await GetRefreshLogAsync(refreshLog)).PurchaseStatus,
        };
        Assert.Contains(PurchaseStatus.SUCCESS, statuses);
        Assert.Contains(PurchaseStatus.DUPLICATE_TRANSACTION, statuses);
        Assert.Equal(
            1,
            await BattleTicketsPurchasedAsync(avatar) + await RefreshTicketsPurchasedAsync(avatar)
        );
    }

    [Fact]
    public async Task Battle_SameJobRunningTwiceAtOnce_GrantsOnce()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 1m));
        HoldUntilBothJobsAreValidated();

        await Task.WhenAll(RunBattleAsync(logId), RunBattleAsync(logId));

        Assert.Equal(PurchaseStatus.SUCCESS, (await GetBattleLogAsync(logId)).PurchaseStatus);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
    }

    /// <summary>
    /// Makes the next two jobs both finish tracking before either checks the payment, so
    /// they reach the grant at the same time.
    /// </summary>
    private void HoldUntilBothJobsAreValidated()
    {
        var arrived = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Tracking.BeforeSuccess = async _ =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                gate.SetResult();
            }

            await gate.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
    }
}
