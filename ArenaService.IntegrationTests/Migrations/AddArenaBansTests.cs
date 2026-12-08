using ArenaService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ArenaService.IntegrationTests.Migrations;

[Collection(PostgresCollection.Name)]
public class AddArenaBansTests
{
    private const string PreviousMigration = "20261201004708_AddUsedTicketPurchaseTxOutcome";

    private readonly PostgresTestFixture _fixture;

    public AddArenaBansTests(PostgresTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task CreatesTheTable_AndCanBeReverted()
    {
        var options = PostgresTestFixture.CreateOptions(await _fixture.CreateDatabaseAsync());
        await using var context = PostgresTestFixture.CreateContext(options);

        Assert.Equal(0, await context.ArenaBans.CountAsync());

        await context.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        var tables = await context
            .Database.SqlQueryRaw<string>(
                "SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_name = 'arena_bans'"
            )
            .ToListAsync();
        Assert.Empty(tables);

        await context.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(0, await context.ArenaBans.CountAsync());
    }
}
