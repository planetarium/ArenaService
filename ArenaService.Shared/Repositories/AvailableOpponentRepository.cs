namespace ArenaService.Shared.Repositories;

using ArenaService.Shared.Constants;
using ArenaService.Shared.Data;
using ArenaService.Shared.Models;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;

public interface IAvailableOpponentRepository
{
    Task<List<AvailableOpponent>> GetAvailableOpponents(
        Address avatarAddress,
        int roundId,
        Func<IQueryable<AvailableOpponent>, IQueryable<AvailableOpponent>>? includeQuery = null
    );
    Task<AvailableOpponent?> GetAvailableOpponent(
        Address avatarAddress,
        int roundId,
        Address opponentAvatarAddress,
        Func<IQueryable<AvailableOpponent>, IQueryable<AvailableOpponent>>? includeQuery = null
    );
    Task<List<AvailableOpponent>> RefreshAvailableOpponents(
        int seasonId,
        int roundId,
        Address avatarAddress,
        List<(Address, int)> opponentAvatarAddresses
    );
    Task<AvailableOpponent> UpdateAvailableOpponent(
        Address avatarAddress,
        int roundId,
        Address opponentAvatarAddress,
        Action<AvailableOpponent> updateFields
    );
    Task<AvailableOpponent> UpdateAvailableOpponent(
        AvailableOpponent availableOpponent,
        Action<AvailableOpponent> updateFields
    );
    Task<int?> GetSuccessBattleId(int availableOpponentId);
    Task<bool> TrySetSuccessBattleId(int availableOpponentId, int battleId);
}

public class AvailableOpponentRepository : IAvailableOpponentRepository
{
    private readonly ArenaDbContext _context;
    private readonly IArenaBanListSource _banList;

    /// <summary>
    /// Opponents that are banned (<paramref name="banList"/>) are left out of
    /// <see cref="GetAvailableOpponents"/> and <see cref="GetAvailableOpponent"/>, so they are
    /// neither shown nor fought, even if they were picked before the ban.
    /// </summary>
    public AvailableOpponentRepository(
        ArenaDbContext context,
        IArenaBanListSource? banList = null
    )
    {
        _context = context;
        _banList = banList ?? ArenaBanList.Empty;
    }

    public async Task<List<AvailableOpponent>> GetAvailableOpponents(
        Address avatarAddress,
        int roundId,
        Func<IQueryable<AvailableOpponent>, IQueryable<AvailableOpponent>>? includeQuery = null
    )
    {
        var availableOpponents = await GetActiveOpponentsAsync(avatarAddress, roundId, includeQuery);
        var banList = _banList.Current;
        return availableOpponents
            .Where(ao => !banList.IsAvatarBanned(ao.OpponentAvatarAddress))
            .ToList();
    }

    /// <summary>The avatar's current opponents in the round, banned ones included.</summary>
    private async Task<List<AvailableOpponent>> GetActiveOpponentsAsync(
        Address avatarAddress,
        int roundId,
        Func<IQueryable<AvailableOpponent>, IQueryable<AvailableOpponent>>? includeQuery = null
    )
    {
        var query = _context.AvailableOpponents.AsQueryable().AsNoTracking();

        if (includeQuery != null)
        {
            query = includeQuery(query);
        }

        return await query
            .Where(ao =>
                ao.AvatarAddress == avatarAddress && ao.RoundId == roundId && ao.DeletedAt == null
            )
            .ToListAsync();
    }

    public async Task<AvailableOpponent?> GetAvailableOpponent(
        Address avatarAddress,
        int roundId,
        Address opponentAvatarAddress,
        Func<IQueryable<AvailableOpponent>, IQueryable<AvailableOpponent>>? includeQuery = null
    )
    {
        var query = _context.AvailableOpponents.AsQueryable().AsNoTracking();

        if (includeQuery != null)
        {
            query = includeQuery(query);
        }

        if (_banList.Current.IsAvatarBanned(opponentAvatarAddress))
        {
            return null;
        }

        return await query.FirstOrDefaultAsync(ao =>
            ao.RoundId == roundId
            && ao.AvatarAddress == avatarAddress
            && ao.OpponentAvatarAddress == opponentAvatarAddress
            && ao.SuccessBattleId == null
            && ao.DeletedAt == null
        );
    }

    public async Task<List<AvailableOpponent>> RefreshAvailableOpponents(
        int seasonId,
        int roundId,
        Address avatarAddress,
        List<(Address, int)> opponents
    )
    {
        // Runs in the caller's transaction so the refresh commits together with the ticket deduction.
        // Banned opponents are replaced too, so they do not come back if the ban is lifted.
        var existOpponents = await GetActiveOpponentsAsync(avatarAddress, roundId);

        foreach (var existOpponent in existOpponents)
        {
            existOpponent.DeletedAt = DateTime.UtcNow;

            _context.AvailableOpponents.Update(existOpponent);
        }

        var newOpponents = new List<AvailableOpponent>();

        foreach (var opponent in opponents)
        {
            var newOpponent = new AvailableOpponent
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                RoundId = roundId,
                GroupId = opponent.Item2,
                OpponentAvatarAddress = opponent.Item1,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            newOpponents.Add(newOpponent);
        }

        await _context.AvailableOpponents.AddRangeAsync(newOpponents);
        await _context.SaveChangesAsync();

        return newOpponents;
    }

    public async Task<AvailableOpponent> UpdateAvailableOpponent(
        Address avatarAddress,
        int roundId,
        Address opponentAvatarAddress,
        Action<AvailableOpponent> updateFields
    )
    {
        var availableOpponent = await GetAvailableOpponent(
            avatarAddress,
            roundId,
            opponentAvatarAddress
        );

        if (availableOpponent is null)
        {
            throw new ArgumentException("AvailableOpponent not found");
        }

        return await UpdateAvailableOpponent(availableOpponent, updateFields);
    }

    public async Task<AvailableOpponent> UpdateAvailableOpponent(
        AvailableOpponent availableOpponent,
        Action<AvailableOpponent> updateFields
    )
    {
        updateFields(availableOpponent);

        availableOpponent.UpdatedAt = DateTime.UtcNow;

        _context.AvailableOpponents.Update(availableOpponent);
        await _context.SaveChangesAsync();

        return availableOpponent;
    }

    public async Task<int?> GetSuccessBattleId(int availableOpponentId)
    {
        return await _context.AvailableOpponents
            .Where(ao => ao.Id == availableOpponentId)
            .Select(ao => ao.SuccessBattleId)
            .SingleOrDefaultAsync();
    }

    public async Task<bool> TrySetSuccessBattleId(int availableOpponentId, int battleId)
    {
        var rowsAffected = await _context.AvailableOpponents
            .Where(ao => ao.Id == availableOpponentId && ao.SuccessBattleId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(ao => ao.SuccessBattleId, battleId)
                .SetProperty(ao => ao.UpdatedAt, DateTime.UtcNow));

        return rowsAffected > 0;
    }
}
