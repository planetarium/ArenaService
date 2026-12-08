using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;

namespace ArenaService.Tests.Utils;

/// <summary>
/// An in-memory <see cref="IArenaBanRepository"/> whose active bans the test sets, and that can
/// be made to fail like an unreachable database.
/// </summary>
public class FakeArenaBanRepository : IArenaBanRepository
{
    private readonly object _lock = new();
    private List<ArenaBan> _bans = new();

    public Exception? Failure { get; set; }

    public int Reads { get; private set; }

    public void Set(IEnumerable<Address> agents, IEnumerable<Address> avatars)
    {
        var id = 0;
        var bans = agents
            .Select(a => new ArenaBan { Id = ++id, Kind = ArenaBanKind.AGENT, Address = a })
            .Concat(
                avatars.Select(a => new ArenaBan
                {
                    Id = ++id,
                    Kind = ArenaBanKind.AVATAR,
                    Address = a,
                })
            )
            .ToList();
        lock (_lock)
        {
            _bans = bans;
        }
    }

    public Task<List<ArenaBan>> GetActiveBansAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            Reads++;
            if (Failure is { } failure)
            {
                throw failure;
            }

            return Task.FromResult(_bans.ToList());
        }
    }

    public Task<ArenaBanChange> AddBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? reason,
        string? createdBy,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException();

    public Task<ArenaBanChange> RemoveBansAsync(
        IReadOnlyCollection<Address> agentAddresses,
        IReadOnlyCollection<Address> avatarAddresses,
        string? removedBy,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException();
}
