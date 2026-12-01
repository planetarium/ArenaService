using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using ModelTxStatus = ArenaService.Shared.Models.Enums.TxStatus;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// A second run of the same purchase job that is still tracking when the first run settles
/// the purchase does not change the settled log.
/// </summary>
public class LateJobRunTests : TicketPurchaseTestBase
{
    public LateJobRunTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_LateRunDoesNotOverwriteTheSettledLog()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 2.1m), count: 2);

        await RunWithALateSecondRunAsync(() => RunBattleAsync(logId));

        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.SUCCESS, log.PurchaseStatus);
        Assert.Equal(2.1m, log.AmountPaid);
        Assert.Equal(ModelTxStatus.SUCCESS, log.TxStatus);
        Assert.Equal(2, await BattleTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Refresh_LateRunDoesNotOverwriteTheSettledLog()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddRefreshLogAsync(avatar, AddPayment(agent, 0.5m));

        await RunWithALateSecondRunAsync(() => RunRefreshAsync(logId));

        var log = await GetRefreshLogAsync(logId);
        Assert.Equal(PurchaseStatus.INSUFFICIENT_PAYMENT, log.PurchaseStatus);
        Assert.StartsWith("InsufficientPayment: ", log.ExceptionNames);
        Assert.Equal(0, await RefreshTicketsPurchasedAsync(avatar));
    }

    [Fact]
    public async Task Battle_RunThatLoadedTheLogBeforeAnotherSettledIt_StopsWithoutWriting()
    {
        var agent = new PrivateKey().Address;
        var avatar = await JoinAsync(agent);
        var logId = await AddBattleLogAsync(avatar, AddPayment(agent, 1m));
        var calls = 0;
        var lateRunWaiting = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var otherRunDone = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        // The first run loads the log while it is PENDING and waits before writing TRACKING.
        BeforeSeasonLoad = async () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                lateRunWaiting.SetResult();
                await otherRunDone.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        };

        var lateRun = RunBattleAsync(logId);
        await lateRunWaiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("success", await RunBattleAsync(logId));
        otherRunDone.SetResult();

        Assert.Equal("Already processed", await lateRun);
        var log = await GetBattleLogAsync(logId);
        Assert.Equal(PurchaseStatus.SUCCESS, log.PurchaseStatus);
        Assert.Equal(1m, log.AmountPaid);
        Assert.Equal(1, await BattleTicketsPurchasedAsync(avatar));
    }

    /// <summary>
    /// Starts a run that stops right before its first tx status update, lets a second run
    /// of the same job finish, then lets the first run continue.
    /// </summary>
    private async Task RunWithALateSecondRunAsync(Func<Task<string>> run)
    {
        var calls = 0;
        var lateRunWaiting = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var otherRunDone = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        Tracking.BeforeStatusUpdate = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                lateRunWaiting.SetResult();
                await otherRunDone.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        };

        var lateRun = run();
        await lateRunWaiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await run();
        otherRunDone.SetResult();
        await lateRun;
    }
}
