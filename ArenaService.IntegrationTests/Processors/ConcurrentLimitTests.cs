using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Microsoft.EntityFrameworkCore;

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

    [Fact]
    public async Task Battle_TwoPaymentsForTheLastTicketOfTheSeason_LeaveTheRoundCountRight()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var agent = new PrivateKey().Address;
            var avatar = await JoinAsync(agent);
            // The round has room, but 39 of the 40 tickets allowed per season are bought; the
            // 40th costs 4.9. The losing grant raises the round count before the season
            // update fails, so that has to be rolled back.
            await SetBattleTicketsPurchasedAsync(avatar, 1, seasonCount: 39);
            var firstTx = AddPayment(agent, 4.9m);
            var secondTx = AddPayment(agent, 4.9m);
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

            await using var context = CreateContext();
            var round = await context.BattleTicketStatusesPerRound.AsNoTracking()
                .SingleAsync(s => s.RoundId == Round.Id && s.AvatarAddress == avatar);
            var season = await context.BattleTicketStatusesPerSeason.AsNoTracking()
                .SingleAsync(s => s.SeasonId == Season.Id && s.AvatarAddress == avatar);
            Assert.Equal(2, round.PurchaseCount);
            Assert.Equal(DefaultBattleTickets + 2, round.RemainingCount);
            Assert.Equal(40, season.PurchaseCount);
        }
    }

    [Fact]
    public async Task Refresh_TwoPaymentsForTheLastTicket_GrantOneAndRecordBothOutcomes()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var agent = new PrivateKey().Address;
            var avatar = await JoinAsync(agent);
            // 4 of the 5 refresh tickets allowed per round are bought; the 5th costs 5.
            await SetRefreshTicketsPurchasedAsync(avatar, 4);
            var firstTx = AddPayment(agent, 5m);
            var secondTx = AddPayment(agent, 5m);
            var first = await AddRefreshLogAsync(avatar, firstTx);
            var second = await AddRefreshLogAsync(avatar, secondTx);
            HoldUntilBothJobsAreValidated();

            await Task.WhenAll(RunRefreshAsync(first), RunRefreshAsync(second));

            var logs = new[]
            {
                (Log: await GetRefreshLogAsync(first), Used: await GetUsedTxAsync(firstTx)),
                (Log: await GetRefreshLogAsync(second), Used: await GetUsedTxAsync(secondTx)),
            };
            Assert.Equal(
                new[] { PurchaseStatus.SUCCESS, PurchaseStatus.NO_REMAINING_PURCHASE_COUNT },
                logs.Select(l => l.Log.PurchaseStatus).OrderBy(s => s)
            );
            Assert.All(logs, l => Assert.Equal(l.Log.PurchaseStatus, l.Used!.Outcome));
            Assert.Equal(5, await RefreshTicketsPurchasedAsync(avatar));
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
