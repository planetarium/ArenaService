using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArenaService.Shared.Data;

/// <summary>
/// Applies pending EF Core migrations when the API starts (<c>Database__MigrateOnStartup</c>, on by default).
/// <para>
/// Several pods may start at once (a rolling update, or the API and a second replica), and EF Core 8 does not
/// serialize <c>Migrate</c> across processes, so the work runs under a PostgreSQL session advisory lock: the
/// first process applies the migrations, the others wait for the lock and then find nothing pending.
/// </para>
/// <para>
/// A failure is thrown to the caller on purpose: the new pod then fails to start and, with a rolling update,
/// the old pods keep serving until the database is fixed.
/// </para>
/// </summary>
public static class DatabaseMigrator
{
    public const string SectionName = "Database";
    public const string MigrateOnStartupKey = "MigrateOnStartup";

    /// <summary>Arbitrary constant shared by every arena process ("arena" in ASCII).</summary>
    public const long AdvisoryLockKey = 0x6172656E61;

    public static async Task<IReadOnlyList<string>> MigrateAsync(
        ArenaDbContext context,
        ILogger logger,
        CancellationToken cancellationToken = default
    )
    {
        var database = context.Database;
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            logger.LogInformation("Waiting for the database migration lock");
            await database.ExecuteSqlRawAsync(
                $"SELECT pg_advisory_lock({AdvisoryLockKey})",
                cancellationToken
            );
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
                await database.MigrateAsync(cancellationToken);
                logger.LogInformation("Applied database migration(s): {Migrations}", string.Join(", ", pending));
                return pending;
            }
            finally
            {
                await database.ExecuteSqlRawAsync(
                    $"SELECT pg_advisory_unlock({AdvisoryLockKey})",
                    CancellationToken.None
                );
            }
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }
}
