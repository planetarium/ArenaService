using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArenaService.Shared.Data;

/// <summary>
/// Applies pending EF Core migrations when the API starts (<c>Database__MigrateOnStartup</c>, on by default).
/// <para>
/// Several pods may start at once (a rolling update, or more than one replica), and EF Core 8 does not
/// serialize <c>Migrate</c> across processes, so the work runs under a PostgreSQL session advisory lock: the
/// first process applies the migrations, the others poll for the lock and then find nothing pending. The lock
/// is tied to the database session, so a process that dies while holding it releases it.
/// </para>
/// <para>
/// A failure is thrown to the caller on purpose: the new pod then fails to start. With a readiness probe and a
/// rolling update the old pods keep serving until the database is fixed. Migrations must stay backwards
/// compatible (expand only), because old pods and the back office keep running against the new schema.
/// </para>
/// </summary>
public static class DatabaseMigrator
{
    public const string SectionName = "Database";
    public const string MigrateOnStartupKey = "MigrateOnStartup";

    /// <summary>Arbitrary constant shared by every arena process ("arena" in ASCII).</summary>
    public const long AdvisoryLockKey = 0x6172656E61;

    /// <summary>How long one pod waits for another pod's migration before giving up (and restarting).</summary>
    public static readonly TimeSpan DefaultLockWait = TimeSpan.FromMinutes(15);

    /// <summary>Command timeout while migrating; the connection's normal timeout (30 s) is restored afterwards.</summary>
    public static readonly TimeSpan MigrationCommandTimeout = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    public static async Task<IReadOnlyList<string>> MigrateAsync(
        ArenaDbContext context,
        ILogger logger,
        CancellationToken cancellationToken = default,
        TimeSpan? lockWait = null
    )
    {
        var database = context.Database;
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            await AcquireLockAsync(database, logger, lockWait ?? DefaultLockWait, cancellationToken);
            try
            {
                var pending = (await database.GetPendingMigrationsAsync(cancellationToken)).ToList();
                if (pending.Count == 0)
                {
                    logger.LogInformation("Database is up to date; no migrations to apply");
                    return pending;
                }

                logger.LogInformation(
                    "Applying {Count} database migration(s): {Migrations}",
                    pending.Count,
                    string.Join(", ", pending)
                );
                var previousTimeout = database.GetCommandTimeout();
                database.SetCommandTimeout(MigrationCommandTimeout);
                try
                {
                    await database.MigrateAsync(cancellationToken);
                }
                finally
                {
                    database.SetCommandTimeout(previousTimeout);
                }
                logger.LogInformation("Applied database migration(s): {Migrations}", string.Join(", ", pending));
                return pending;
            }
            finally
            {
                try
                {
                    await database.ExecuteSqlRawAsync(
                        $"SELECT pg_advisory_unlock({AdvisoryLockKey})",
                        CancellationToken.None
                    );
                }
                catch (Exception ex)
                {
                    // Closing the connection below ends the session, which releases the lock anyway.
                    logger.LogWarning(ex, "Could not release the database migration lock explicitly");
                }
            }
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    private static async Task AcquireLockAsync(
        Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade database,
        ILogger logger,
        TimeSpan lockWait,
        CancellationToken cancellationToken
    )
    {
        var deadline = DateTimeOffset.UtcNow + lockWait;
        var logged = false;
        while (true)
        {
            var acquired = await database
                .SqlQueryRaw<bool>($"SELECT pg_try_advisory_lock({AdvisoryLockKey}) AS \"Value\"")
                .SingleAsync(cancellationToken);
            if (acquired)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"Another process held the database migration lock for more than {lockWait}."
                );
            }

            if (!logged)
            {
                logger.LogInformation("Another process is migrating the database; waiting for it to finish");
                logged = true;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }
    }
}
