using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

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

    [Fact]
    public async Task WaitsWhileAnotherSessionHoldsTheLock_ThenProceeds()
    {
        var connectionString = await _fixture.CreateEmptyDatabaseAsync();
        var options = PostgresTestFixture.CreateOptions(connectionString);
        await using var holder = await OpenLockedAsync(connectionString);

        await using var context = PostgresTestFixture.CreateContext(options);
        var run = DatabaseMigrator.MigrateAsync(context, NullLogger.Instance);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.False(run.IsCompleted);

        await holder.CloseAsync(); // the holder's session ends, releasing its lock
        Assert.NotEmpty(await run.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.True(await LockIsFreeAsync(connectionString));
    }

    [Fact]
    public async Task GivesUpAfterTheLockWait()
    {
        var connectionString = await _fixture.CreateEmptyDatabaseAsync();
        var options = PostgresTestFixture.CreateOptions(connectionString);
        await using var holder = await OpenLockedAsync(connectionString);

        await using var context = PostgresTestFixture.CreateContext(options);
        await Assert.ThrowsAsync<TimeoutException>(
            () => DatabaseMigrator.MigrateAsync(context, NullLogger.Instance, lockWait: TimeSpan.FromSeconds(1))
        );
        Assert.NotEmpty(await context.Database.GetPendingMigrationsAsync());
    }

    private static async Task<NpgsqlConnection> OpenLockedAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT pg_advisory_lock({DatabaseMigrator.AdvisoryLockKey})", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    private static async Task<bool> LockIsFreeAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({DatabaseMigrator.AdvisoryLockKey})", connection);
        return (bool)(await command.ExecuteScalarAsync())!;
    }
}
