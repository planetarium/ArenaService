using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;

namespace ArenaService.IntegrationTests.Processors;

/// <summary>
/// Two payments that each fit the purchase limit alone but not together. The one that loses
/// may find the limit used up only when granting, after its own check passed; its tx must
/// still be recorded with the outcome it ended with.
/// </summary>
public class ConcurrentLimitTests : TicketPurchaseTestBase
{
    public ConcurrentLimitTests(PostgresTestFixture fixture)
        : base(fixture) { }

    [Fact]
    public async Task Battle_TwoPaymentsForTheLastTicket_GrantOneAndRecordBothOutcomes()
    {
        // Repeated, as which job checks the limit before the other grants depends on timing.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var agent = new PrivateKey().Address;
            var avatar = await JoinAsync(agent);
            // 7 of the 8 tickets allowed per round are bought; the 8th costs 1.7.
            await SetBattleTicketsPurchasedAsync(avatar, 7);
            var firstTx = AddPayment(agent, 1.7m);
            var secondTx = AddPayment(agent, 1.7m);
            var first = await AddBattleLogAsync(avatar, firstTx);
            var second = await AddBattleLogAsync(avatar, secondTx);
            HoldUntilBothJobsAreValidated();

            await Task.WhenAll(RunBattleAsync(first), RunBattleAsync(second));

            var logs = new[]
            {
                (Log: await GetBattleLogAsync(first), Used: await GetUsedTxAsync(firstTx)),
                (Log: await GetBattleLogAsync(second), Used: await GetUsedTxAsync(secondTx)),
            };
            Assert.Equal(
                new[] { PurchaseStatus.SUCCESS, PurchaseStatus.NO_REMAINING_PURCHASE_COUNT },
                logs.Select(l => l.Log.PurchaseStatus).OrderBy(s => s)
            );
            Assert.All(logs, l => Assert.Equal(l.Log.PurchaseStatus, l.Used!.Outcome));
            Assert.Equal(8, await BattleTicketsPurchasedAsync(avatar));
        }
    }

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
