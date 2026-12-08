using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ArenaService.Shared.Constants;
using ArenaService.Shared.Exceptions;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using StackExchange.Redis;

namespace ArenaService.Shared.Repositories;

public interface IRankingRepository
{
    Task<string?> GetRankingStatus(int seasonId, int roundIndex);

    Task UpdateScoreAsync(Address avatarAddress, int seasonId, int roundIndex, int scoreChange);

    Task<int> GetRankAsync(Address avatarAddress, int seasonId, int roundIndex);

    Task<List<(Address AvatarAddress, int Score)>> GetScoresAsync(int seasonId, int roundIndex);

    Task<int> GetScoreAsync(Address avatarAddress, int seasonId, int roundIndex);

    Task InitRankingAsync(
        List<(Address AvatarAddress, int Score)> rankingData,
        int seasonId,
        int roundIndex,
        int roundInterval
    );

    Task<Dictionary<int, (Address AvatarAddress, int Score)>> SelectBattleOpponentsAsync(
        Address avatarAddress,
        int seasonId,
        int roundIndex,
        bool isFirstRound
    );

    Task CopyRoundDataAsync(
        int seasonId,
        int sourceRoundIndex,
        int targetRoundIndex,
        int roundInterval
    );

    Task<int> GetRankingCountAsync(int seasonId, int roundIndex);

    Task ClearAllRankingCacheAsync();

    /// <summary>
    /// Removes the banned avatars (<see cref="ArenaBanList"/>) from every round's ranking and
    /// returns how many entries were removed.
    /// </summary>
    Task<long> RemoveBannedAvatarsAsync();
}

public class RankingRepository : IRankingRepository
{
    private readonly Random _random = new();
    public const int CacheRoundCount = 5;
    public const string RankingKeyFormat = "season:{0}:round:{1}:ranking";
    public const string ParticipantKeyFormat = "participant:{0}";
    public const string StatusKeyFormat = "season:{0}:round:{1}:ranking:status";

    private static readonly Regex RankingKeyRegex = new(
        @"^season:\d+:round:\d+:ranking$",
        RegexOptions.Compiled
    );

    private readonly IDatabase _redis;
    private readonly IArenaBanListSource _banList;

    /// <summary>
    /// Banned avatars (<paramref name="banList"/>) are kept out of the rankings: their scores
    /// are not written, they are removed when a round's ranking is built or copied and before
    /// opponents are picked, so no one is matched against them and they take no rank.
    /// </summary>
    public RankingRepository(
        IConnectionMultiplexer redis,
        int? databaseNumber = null,
        IArenaBanListSource? banList = null
    )
    {
        _banList = banList ?? ArenaBanList.Empty;
        if (databaseNumber is null)
        {
            _redis = redis.GetDatabase();
        }
        else
        {
            _redis = redis.GetDatabase(databaseNumber.Value);
        }
    }

    public async Task<string?> GetRankingStatus(int seasonId, int roundIndex)
    {
        string statusKey = string.Format(StatusKeyFormat, seasonId, roundIndex);
        var rankingStatus = await _redis.StringGetAsync(statusKey);
        return rankingStatus;
    }

    public async Task UpdateScoreAsync(
        Address avatarAddress,
        int seasonId,
        int roundIndex,
        int scoreChange
    )
    {
        await InsureRankingStatus(seasonId, roundIndex);

        if (_banList.Current.IsAvatarBanned(avatarAddress))
        {
            return;
        }

        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);
        string participantKey = string.Format(
            ParticipantKeyFormat,
            avatarAddress.ToHex().ToLower()
        );

        await _redis.SortedSetIncrementAsync(rankingKey, participantKey, scoreChange);
    }

    public async Task<int> GetRankAsync(Address avatarAddress, int seasonId, int roundIndex)
    {
        await InsureRankingStatus(seasonId, roundIndex);

        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);
        string participantKey = string.Format(
            ParticipantKeyFormat,
            avatarAddress.ToHex().ToLower()
        );

        var score = await _redis.SortedSetScoreAsync(rankingKey, participantKey);

        if (!score.HasValue)
        {
            throw new NotRankedException($"Participant {avatarAddress} not found.");
        }

        var higherScoresCount = (
            await _redis.SortedSetRangeByScoreWithScoresAsync(
                rankingKey,
                double.PositiveInfinity,
                score.Value
            )
        ).Length;

        return higherScoresCount;
    }

    public async Task<List<(Address AvatarAddress, int Score)>> GetScoresAsync(
        int seasonId,
        int roundIndex
    )
    {
        await InsureRankingStatus(seasonId, roundIndex);

        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);

        var scores = await _redis.SortedSetRangeByRankWithScoresAsync(rankingKey);
        var banList = _banList.Current;

        return scores
            .Select(
                (entry) =>
                {
                    var parts = entry.Element.ToString().Split(':');
                    var avatarAddress = new Address(parts[1]!);

                    return (AvatarAddress: avatarAddress, Score: (int)entry.Score);
                }
            )
            .Where(entry => !banList.IsAvatarBanned(entry.AvatarAddress))
            .ToList();
    }

    public async Task<int> GetRankingCountAsync(int seasonId, int roundIndex)
    {
        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);

        int totalRankingCount = (int)await _redis.SortedSetLengthAsync(rankingKey);

        return totalRankingCount;
    }

    public async Task<int> GetScoreAsync(Address avatarAddress, int seasonId, int roundIndex)
    {
        await InsureRankingStatus(seasonId, roundIndex);

        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);
        string participantKey = string.Format(
            ParticipantKeyFormat,
            avatarAddress.ToHex().ToLower()
        );

        var score = await _redis.SortedSetScoreAsync(rankingKey, participantKey);
        return score.HasValue
            ? (int)score.Value
            : throw new NotRankedException($"Participant {avatarAddress} not found.");
    }

    public async Task<
        Dictionary<int, (Address AvatarAddress, int Score)>
    > SelectBattleOpponentsAsync(
        Address avatarAddress,
        int seasonId,
        int roundIndex,
        bool isFirstRound
    )
    {
        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);
        string participantKey = string.Format(
            ParticipantKeyFormat,
            avatarAddress.ToHex().ToLower()
        );

        // Rankings are kept clean by the writes, the init and copy paths and the purge after
        // each ban list refresh, so this guard only needs to run now and then rather than on
        // every request, which matters once thousands of avatars are banned.
        await RemoveBannedAvatarsOccasionallyAsync(rankingKey, _banList.Current);

        int totalRankingCount = (int)await _redis.SortedSetLengthAsync(rankingKey);

        if (totalRankingCount <= 40)
        {
            throw new CalcAOFailedException(
                $"Total ranking count is under 40 - {totalRankingCount}"
            );
        }
        if (!isFirstRound && totalRankingCount > 1000)
        {
            totalRankingCount = 1000;
        }

        long? myRank = await _redis.SortedSetRankAsync(
            rankingKey,
            participantKey,
            Order.Descending
        );
        if (myRank == null)
        {
            throw new CalcAOFailedException($"Player {avatarAddress} is not ranked.");
        }

        var selectedOpponents = new Dictionary<int, (Address AvatarAddress, int Score)>();
        var usedIndices = new HashSet<int> { (int)myRank.Value };

        foreach (var group in OpponentGroupConstants.Groups)
        {
            var minIndex = (int)Math.Floor(group.Value.MinRange * totalRankingCount);
            var maxIndex = (int)Math.Floor(group.Value.MaxRange * totalRankingCount);

            if (maxIndex >= totalRankingCount)
            {
                maxIndex = totalRankingCount - 1;
            }
            if (minIndex <= 0)
            {
                minIndex = 0;
            }

            var candidateIndices = Enumerable
                .Range(minIndex, maxIndex - minIndex)
                .Where(i => !usedIndices.Contains(i))
                .ToList();

            if (candidateIndices.Count > 0)
            {
                var selectedIndex = candidateIndices[_random.Next(candidateIndices.Count)];
                usedIndices.Add(selectedIndex);

                var opponentEntry = (
                    await _redis.SortedSetRangeByRankWithScoresAsync(
                        rankingKey,
                        selectedIndex,
                        selectedIndex,
                        Order.Descending
                    )
                ).SingleOrDefault();

                if (opponentEntry.Element.IsNull)
                {
                    throw new CalcAOFailedException(
                        $"Failed to retrieve player at rank {selectedIndex + 1}."
                    );
                }

                var parts = opponentEntry.ToString().Split(':');
                var opponentAvatarAddress = new Address(parts[1]!);
                int opponentScore = (int)opponentEntry.Score;

                selectedOpponents[group.Key] = (opponentAvatarAddress, opponentScore);
            }
        }

        if (selectedOpponents.Count != 5)
        {
            throw new CalcAOFailedException($"AO Count is {selectedOpponents.Count}");
        }

        return selectedOpponents;
    }

    public async Task InitRankingAsync(
        List<(Address AvatarAddress, int Score)> rankingData,
        int seasonId,
        int roundIndex,
        int roundInterval
    )
    {
        string statusKey = string.Format(StatusKeyFormat, seasonId, roundIndex);
        await _redis.StringSetAsync(statusKey, RankingStatus.INITIALIZING.ToString());
        string rankingKey = string.Format(RankingKeyFormat, seasonId, roundIndex);
        var banList = _banList.Current;

        foreach (var rankingEntry in rankingData)
        {
            if (banList.IsAvatarBanned(rankingEntry.AvatarAddress))
            {
                continue;
            }

            string participantKey = string.Format(
                ParticipantKeyFormat,
                rankingEntry.AvatarAddress.ToHex().ToLower()
            );
            await _redis.SortedSetAddAsync(rankingKey, participantKey, rankingEntry.Score);
        }

        await RemoveBannedAvatarsAsync(rankingKey);

        await _redis.KeyExpireAsync(
            rankingKey,
            TimeSpan.FromSeconds(
                roundInterval * ArenaServiceConfig.BLOCK_INTERVAL_SECONDS * CacheRoundCount
            )
        );
        await _redis.StringSetAsync(
            statusKey,
            RankingStatus.DONE.ToString(),
            TimeSpan.FromSeconds(
                roundInterval * ArenaServiceConfig.BLOCK_INTERVAL_SECONDS * CacheRoundCount
            )
        );
    }

    public async Task CopyRoundDataAsync(
        int seasonId,
        int sourceRoundIndex,
        int targetRoundIndex,
        int roundInterval
    )
    {
        string statusKey = string.Format(StatusKeyFormat, seasonId, targetRoundIndex);
        await _redis.StringSetAsync(statusKey, RankingStatus.COPYING_IN_PROGRESS.ToString());

        string sourceKey = string.Format(RankingKeyFormat, seasonId, sourceRoundIndex);
        string targetKey = string.Format(RankingKeyFormat, seasonId, targetRoundIndex);

        await _redis.SortedSetCombineAndStoreAsync(SetOperation.Union, targetKey, [sourceKey]);
        await RemoveBannedAvatarsAsync(targetKey);
        await _redis.KeyExpireAsync(
            targetKey,
            TimeSpan.FromSeconds(
                roundInterval * ArenaServiceConfig.BLOCK_INTERVAL_SECONDS * CacheRoundCount
            )
        );
        await _redis.StringSetAsync(
            statusKey,
            RankingStatus.DONE.ToString(),
            TimeSpan.FromSeconds(
                roundInterval * ArenaServiceConfig.BLOCK_INTERVAL_SECONDS * CacheRoundCount
            )
        );
    }

    private async Task InsureRankingStatus(int seasonId, int roundIndex)
    {
        string statusKey = string.Format(StatusKeyFormat, seasonId, roundIndex);
        var rankingStatus = await _redis.StringGetAsync(statusKey);
        if (rankingStatus != RankingStatus.DONE.ToString())
        {
            throw new CacheUnavailableException($"Ranking is {rankingStatus}");
        }
    }

    public async Task ClearAllRankingCacheAsync()
    {
        var server = _redis.Multiplexer.GetServer(_redis.Multiplexer.GetEndPoints().First());
        var keys = server.Keys(pattern: "season:*:round:*:ranking");

        foreach (var key in keys)
        {
            await _redis.KeyDeleteAsync(key);
        }

        var statusKeys = server.Keys(pattern: "season:*:round:*:ranking:status");
        foreach (var key in statusKeys)
        {
            await _redis.KeyDeleteAsync(key);
        }
    }

    public async Task<long> RemoveBannedAvatarsAsync()
    {
        var banList = _banList.Current;
        if (banList.IsEmpty)
        {
            return 0;
        }

        var server = _redis.Multiplexer.GetServer(_redis.Multiplexer.GetEndPoints().First());
        long removed = 0;
        foreach (var key in server.Keys(_redis.Database, pattern: "season:*:round:*:ranking"))
        {
            // The pattern also matches the clan rankings (season:x:round:y:clan:z:ranking).
            if (!RankingKeyRegex.IsMatch(key.ToString()))
            {
                continue;
            }

            removed += await RemoveBannedAvatarsAsync(key, banList);
        }

        return removed;
    }

    private Task<long> RemoveBannedAvatarsAsync(RedisKey rankingKey) =>
        RemoveBannedAvatarsAsync(rankingKey, _banList.Current);

    private async Task<long> RemoveBannedAvatarsAsync(RedisKey rankingKey, ArenaBanList banList)
    {
        if (banList.BannedAvatarAddresses.Count == 0)
        {
            return 0;
        }

        var state = PurgeStates.GetValue(banList, list => new BanListPurgeState(list));
        var removed = await _redis.SortedSetRemoveAsync(rankingKey, state.Members);
        state.PurgedAt[rankingKey.ToString()] = DateTime.UtcNow;
        return removed;
    }

    /// <summary>
    /// Removes the banned avatars from <paramref name="rankingKey"/> unless that was done with
    /// the same ban list in this process less than <see cref="GuardPurgeInterval"/> ago.
    /// </summary>
    private async Task RemoveBannedAvatarsOccasionallyAsync(
        RedisKey rankingKey,
        ArenaBanList banList
    )
    {
        if (
            banList.BannedAvatarAddresses.Count > 0
            && PurgeStates.TryGetValue(banList, out var state)
            && state.PurgedAt.TryGetValue(rankingKey.ToString(), out var purgedAt)
            && DateTime.UtcNow - purgedAt < GuardPurgeInterval
        )
        {
            return;
        }

        await RemoveBannedAvatarsAsync(rankingKey, banList);
    }

    private static readonly TimeSpan GuardPurgeInterval = TimeSpan.FromMinutes(1);

    // Per ban list snapshot: its members as written in the rankings, built once, and when each
    // ranking was last purged with it. Dropped with the snapshot.
    private static readonly ConditionalWeakTable<ArenaBanList, BanListPurgeState> PurgeStates =
        new();

    private sealed class BanListPurgeState
    {
        public BanListPurgeState(ArenaBanList banList)
        {
            Members = banList
                .BannedAvatarAddresses.Select(address =>
                    (RedisValue)string.Format(ParticipantKeyFormat, address.ToHex().ToLower())
                )
                .ToArray();
        }

        public RedisValue[] Members { get; }

        public ConcurrentDictionary<string, DateTime> PurgedAt { get; } = new();
    }
}
