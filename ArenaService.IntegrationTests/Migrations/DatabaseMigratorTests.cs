using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ArenaService.IntegrationTests.Migrations;

[Collection(PostgresCollection.Name)]
public class DatabaseMigratorTests
{
    private readonly PostgresTestFixture _fixture;

    public DatabaseMigratorTests(PostgresTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ConcurrentStarts_ApplyEveryMigrationOnce()
    {
        var connectionString = await _fixture.CreateEmptyDatabaseAsync();
        var options = PostgresTestFixture.CreateOptions(connectionString);

        var runs = await Task.WhenAll(
            Enumerable
                .Range(0, 3)
                .Select(async _ =>
                {
                    await using var context = PostgresTestFixture.CreateContext(options);
                    return await DatabaseMigrator.MigrateAsync(context, NullLogger.Instance);
                })
        );

        await using var check = PostgresTestFixture.CreateContext(options);
        var all = check.Database.GetMigrations().ToList();
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Equal(all, (await check.Database.GetAppliedMigrationsAsync()).ToList());
        // Exactly one process applied the migrations; the others waited for the lock and found nothing to do.
        Assert.Single(runs, r => r.Count == all.Count);
        Assert.Equal(runs.Length - 1, runs.Count(r => r.Count == 0));
        Assert.Equal(0, await check.ArenaBans.CountAsync());
    }

    [Fact]
    public async Task UpToDateDatabase_IsANoOp()
    {
        var options = PostgresTestFixture.CreateOptions(await _fixture.CreateDatabaseAsync());
        await using var context = PostgresTestFixture.CreateContext(options);

        Assert.Empty(await DatabaseMigrator.MigrateAsync(context, NullLogger.Instance));
        Assert.Empty(await DatabaseMigrator.MigrateAsync(context, NullLogger.Instance));
    }
}
