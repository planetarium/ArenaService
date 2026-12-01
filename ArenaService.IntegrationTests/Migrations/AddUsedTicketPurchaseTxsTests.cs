using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Models.BattleTicket;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Models.RefreshTicket;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ArenaService.IntegrationTests.Migrations;

[Collection(PostgresCollection.Name)]
public class AddUsedTicketPurchaseTxsTests
{
    private const string PreviousMigration = "20250620050806_Add RoundIndex";

    private readonly PostgresTestFixture _fixture;

    public AddUsedTicketPurchaseTxsTests(PostgresTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task MarksTxsThatAlreadyBoughtTicketsAsUsed()
    {
        var options = PostgresTestFixture.CreateOptions(await _fixture.CreateEmptyDatabaseAsync());
        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        }

        var avatar = new PrivateKey().Address;
        var boughtTwice = NewTxId();
        var refreshOnly = NewTxId();
        var battleAndRefresh = NewTxId();
        var neverGranted = NewTxId();
        var start = DateTime.UtcNow.AddDays(-1);

        int firstBattle, refreshLog, battleOfBoth;
        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            var first = Battle(avatar, boughtTwice, PurchaseStatus.SUCCESS, start);
            var second = Battle(avatar, boughtTwice, PurchaseStatus.SUCCESS, start.AddHours(1));
            var refresh = Refresh(avatar, refreshOnly, PurchaseStatus.SUCCESS, start);
            var battleOfBothLog = Battle(
                avatar,
                battleAndRefresh,
                PurchaseStatus.SUCCESS,
                start.AddHours(2)
            );
            context.AddRange(
                first,
                second,
                refresh,
                battleOfBothLog,
                Refresh(avatar, battleAndRefresh, PurchaseStatus.SUCCESS, start),
                Battle(avatar, neverGranted, PurchaseStatus.TRACKING, start),
                Battle(avatar, neverGranted, PurchaseStatus.INVALID_SENDER, start),
                Refresh(avatar, neverGranted, PurchaseStatus.DUPLICATE_TRANSACTION, start),
                Refresh(avatar, neverGranted, PurchaseStatus.INSUFFICIENT_PAYMENT, start)
            );
            await context.SaveChangesAsync();
            (firstBattle, refreshLog, battleOfBoth) = (first.Id, refresh.Id, battleOfBothLog.Id);
        }

        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            await context.Database.MigrateAsync();
        }

        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            var used = await context.UsedTicketPurchaseTxs.ToDictionaryAsync(u => u.TxId);

            Assert.Equal(3, used.Count);
            Assert.Equal(TicketPurchaseType.BATTLE, used[boughtTwice].TicketType);
            Assert.Equal(firstBattle, used[boughtTwice].PurchaseLogId);
            Assert.Equal(avatar, used[boughtTwice].AvatarAddress);
            Assert.Equal(TicketPurchaseType.REFRESH, used[refreshOnly].TicketType);
            Assert.Equal(refreshLog, used[refreshOnly].PurchaseLogId);
            Assert.Equal(TicketPurchaseType.BATTLE, used[battleAndRefresh].TicketType);
            Assert.Equal(battleOfBoth, used[battleAndRefresh].PurchaseLogId);
            Assert.False(used.ContainsKey(neverGranted));
            Assert.All(used.Values, u => Assert.Equal(PurchaseStatus.SUCCESS, u.Outcome));
        }
    }

    private static TxId NewTxId() => new(TestUtils.GetRandomBytes(TxId.Size));

    private static BattleTicketPurchaseLog Battle(
        Address avatar,
        TxId txId,
        PurchaseStatus status,
        DateTime at
    ) =>
        new()
        {
            AvatarAddress = avatar,
            SeasonId = 1,
            RoundId = 1,
            TxId = txId,
            PurchaseCount = 1,
            PurchaseStatus = status,
            CreatedAt = at,
            UpdatedAt = at,
        };

    private static RefreshTicketPurchaseLog Refresh(
        Address avatar,
        TxId txId,
        PurchaseStatus status,
        DateTime at
    ) =>
        new()
        {
            AvatarAddress = avatar,
            SeasonId = 1,
            RoundId = 1,
            TxId = txId,
            PurchaseCount = 1,
            PurchaseStatus = status,
            CreatedAt = at,
            UpdatedAt = at,
        };
}
