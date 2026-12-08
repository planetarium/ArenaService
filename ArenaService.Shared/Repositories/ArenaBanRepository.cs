using ArenaService.Shared.Data;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace ArenaService.Shared.Repositories;

/// <summary>Agents and avatars that were banned or unbanned by a database change.</summary>
public record ArenaBanChange(IReadOnlyList<Address> Agents, IReadOnlyList<Address> Avatars)
{
    public int Count => Agents.Count + Avatars.Count;
}

/// <summary>The operator ban list kept in the <c>arena_bans</c> table.</summary>
public interface IArenaBanRepository
{
    /// <summary>Every ban that has not been lifted.</summary>
    Task<List<ArenaBan>> GetActiveBansAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Bans the given agents and avatars in one transaction and returns the ones that were not
    /// banned before. An address that is already banned is left as it is; one whose ban was
    /// lifted is banned again with the new reason and author.
    /// </summary>
    Task<ArenaBanChange> AddBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? reason,
        string? createdBy,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Lifts the bans of the given agents and avatars in one transaction and returns the ones
    /// that were banned. The rows are kept with <see cref="ArenaBan.RemovedAt"/> set.
    /// </summary>
    Task<ArenaBanChange> RemoveBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? removedBy,
        CancellationToken cancellationToken = default
    );
}

public class ArenaBanRepository : IArenaBanRepository
{
    // A single statement per kind, so concurrent requests for the same address cannot both
    // insert it, and an address that is already banned keeps its row untouched.
    private const string AddSql =
        @"INSERT INTO arena_bans (kind, address, reason, created_by, created_at)
          SELECT @kind, a, @reason, @actor, @now FROM unnest(@addresses) AS a
          ON CONFLICT (kind, address) DO UPDATE
              SET reason = EXCLUDED.reason,
                  created_by = EXCLUDED.created_by,
                  created_at = EXCLUDED.created_at,
                  removed_at = NULL,
                  removed_by = NULL
              WHERE arena_bans.removed_at IS NOT NULL
          RETURNING address";

    private const string RemoveSql =
        @"UPDATE arena_bans SET removed_at = @now, removed_by = @actor
          WHERE kind = @kind AND address = ANY(@addresses) AND removed_at IS NULL
          RETURNING address";

    private readonly ArenaDbContext _context;

    public ArenaBanRepository(ArenaDbContext context)
    {
        _context = context;
    }

    public Task<List<ArenaBan>> GetActiveBansAsync(CancellationToken cancellationToken = default) =>
        _context
            .ArenaBans.AsNoTracking()
            .Where(b => b.RemovedAt == null)
            .OrderBy(b => b.Id)
            .ToListAsync(cancellationToken);

    public Task<ArenaBanChange> AddBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? reason,
        string? createdBy,
        CancellationToken cancellationToken = default
    ) =>
        ChangeAsync(
            AddSql,
            agentAddresses,
            avatarAddresses,
            reason,
            createdBy,
            cancellationToken
        );

    public Task<ArenaBanChange> RemoveBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? removedBy,
        CancellationToken cancellationToken = default
    ) =>
        ChangeAsync(
            RemoveSql,
            agentAddresses,
            avatarAddresses,
            reason: null,
            removedBy,
            cancellationToken
        );

    private async Task<ArenaBanChange> ChangeAsync(
        string sql,
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? reason,
        string? actor,
        CancellationToken cancellationToken
    )
    {
        var now = DateTime.UtcNow;
        await using var transaction = await _context.Database.BeginTransactionAsync(
            cancellationToken
        );
        var agents = await ExecuteAsync(
            sql,
            ArenaBanKind.AGENT,
            agentAddresses,
            reason,
            actor,
            now,
            transaction,
            cancellationToken
        );
        var avatars = await ExecuteAsync(
            sql,
            ArenaBanKind.AVATAR,
            avatarAddresses,
            reason,
            actor,
            now,
            transaction,
            cancellationToken
        );
        await transaction.CommitAsync(cancellationToken);
        return new ArenaBanChange(agents, avatars);
    }

    private async Task<List<Address>> ExecuteAsync(
        string sql,
        ArenaBanKind kind,
        IReadOnlyCollection<Address> addresses,
        string? reason,
        string? actor,
        DateTime now,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken
    )
    {
        // Stored as by AddressConverter: lowercase hex without 0x. Duplicates would make the
        // upsert touch a row twice, which PostgreSQL rejects.
        // Sorted, so that concurrent requests lock the rows they share in the same order.
        var hexes = addresses
            .Select(a => a.ToHex().ToLower())
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (hexes.Length == 0)
        {
            return [];
        }

        var connection = (NpgsqlConnection)_context.Database.GetDbConnection();
        await using var command = new NpgsqlCommand(sql, connection)
        {
            Transaction = (NpgsqlTransaction)transaction.GetDbTransaction(),
        };
        command.Parameters.Add(new NpgsqlParameter<int>("kind", (int)kind));
        command.Parameters.Add(
            new NpgsqlParameter("addresses", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = hexes,
            }
        );
        command.Parameters.Add(
            new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = (object?)reason ?? DBNull.Value }
        );
        command.Parameters.Add(
            new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = (object?)actor ?? DBNull.Value }
        );
        command.Parameters.Add(new NpgsqlParameter<DateTime>("now", NpgsqlDbType.TimestampTz) { TypedValue = now });

        var changed = new List<Address>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            changed.Add(new Address(reader.GetString(0)));
        }

        return changed;
    }
}
