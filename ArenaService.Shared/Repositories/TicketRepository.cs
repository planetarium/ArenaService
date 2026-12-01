namespace ArenaService.Shared.Repositories;

using ArenaService.Shared.Constants;
using ArenaService.Shared.Data;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.BattleTicket;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Models.RefreshTicket;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;

public interface ITicketRepository
{
    /// <summary>
    /// Purchases that ended without tickets and have not been reviewed, e.g. for a refund.
    /// Left out are INVALID_SENDER and INVALID_RECIPIENT claims, whose claimer made no
    /// payment, and logs whose tx bought tickets. A tx is listed once: through the purchase
    /// it settled if it has a used-tx record, otherwise through its earliest failed log.
    /// </summary>
    Task<List<BattleTicketPurchaseLog>> GetUnReviewedBattleTicketPurchasesAsync();

    /// <inheritdoc cref="GetUnReviewedBattleTicketPurchasesAsync"/>
    Task<List<RefreshTicketPurchaseLog>> GetUnReviewedRefreshTicketPurchasesAsync();
    Task<RefreshTicketStatusPerRound> AddRefreshTicketStatusPerRound(
        int seasonId,
        int roundId,
        Address avatarAddress,
        int refreshTicketPolicyId,
        int remainingCount,
        int usedCount,
        int purchaseCount
    );

    Task<RefreshTicketStatusPerRound?> GetRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress
    );
    Task<BattleTicketStatusPerRound?> GetBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress
    );

    Task<BattleTicketStatusPerSeason?> GetBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress
    );

    Task<BattleTicketStatusPerRound> AddBattleTicketStatusPerRound(
        int seasonId,
        int roundId,
        Address avatarAddress,
        int battleTicketPolicyId,
        int remainingCount,
        int usedCount,
        int purchaseCount
    );

    Task<BattleTicketStatusPerSeason> AddBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        int battleTicketPolicyId,
        int usedCount,
        int purchaseCount
    );

    Task<BattleTicketPurchaseLog?> GetBattleTicketPurchaseLogById(int purchaseLogId);
    Task<RefreshTicketPurchaseLog?> GetRefreshTicketPurchaseLogById(int purchaseLogId);

    /// <summary>
    /// Returns the record of the purchase that redeemed <paramref name="txId"/>, or null if
    /// the tx has not bought any tickets.
    /// </summary>
    Task<UsedTicketPurchaseTx?> GetUsedTicketPurchaseTx(TxId txId);

    /// <summary>
    /// Records that <paramref name="txId"/> settled the given purchase log with
    /// <paramref name="outcome"/>, unless the tx is already used. Call it inside the DB
    /// transaction that writes the purchase's outcome, and write it only when this returns
    /// true. If another transaction is recording the same tx, this waits for it and returns
    /// false once it commits.
    /// </summary>
    /// <returns>True if this call recorded the tx; false if it was already used.</returns>
    Task<bool> TryUseTicketPurchaseTx(
        TxId txId,
        TicketPurchaseType ticketType,
        int purchaseLogId,
        Address avatarAddress,
        PurchaseStatus outcome
    );

    /// <summary>Changes the recorded outcome of a used tx.</summary>
    Task SetUsedTicketPurchaseTxOutcome(TxId txId, PurchaseStatus outcome);

    /// <summary>
    /// Marks a purchase as reviewed, which is how the back office records a refund. For a
    /// failed payment by the purchaser (INSUFFICIENT_PAYMENT, NO_REMAINING_PURCHASE_COUNT or
    /// DUPLICATE_TRANSACTION) the tx is first recorded as used by this purchase, if it has no
    /// record yet, so that it cannot buy tickets afterwards. The purchase is not marked if its
    /// tx bought tickets or is recorded for another purchase. Other statuses are marked
    /// without touching the tx, so a claim by someone else never reserves it.
    /// </summary>
    Task<TicketPurchaseReviewResult> MarkTicketPurchaseReviewedAsync(
        TicketPurchaseType ticketType,
        int purchaseLogId
    );

    /// <summary>
    /// Returns a battle or refresh purchase other than the given one that bought tickets with
    /// <paramref name="txId"/>, or null. Such a purchase has no used-tx record if it was
    /// granted by a version without that table, e.g. one still running after the migration.
    /// </summary>
    Task<UsedTicketPurchaseTx?> FindSuccessfulPurchaseWithTx(
        TxId txId,
        TicketPurchaseType exceptType,
        int exceptPurchaseLogId
    );

    Task<BattleTicketPurchaseLog> AddBattleTicketPurchaseLog(
        int seasonId,
        int roundId,
        Address avatarAddress,
        TxId txId,
        int purchaseCount
    );

    Task<RefreshTicketPurchaseLog> AddRefreshTicketPurchaseLog(
        int seasonId,
        int roundId,
        Address avatarAddress,
        TxId txId,
        int purchaseCount
    );

    /// <summary>
    /// Updates a battle ticket purchase log only while it is PENDING or TRACKING, in one
    /// conditional UPDATE, so a late or repeated purchase job cannot change a log that has
    /// reached its final status. A null argument leaves its column as it is.
    /// </summary>
    /// <returns>Whether the log was updated.</returns>
    Task<bool> TryUpdateInProgressBattleTicketPurchaseLog(
        int purchaseLogId,
        PurchaseStatus? purchaseStatus = null,
        TxStatus? txStatus = null,
        string? exceptionNames = null,
        decimal? amountPaid = null
    );

    /// <inheritdoc cref="TryUpdateInProgressBattleTicketPurchaseLog"/>
    Task<bool> TryUpdateInProgressRefreshTicketPurchaseLog(
        int purchaseLogId,
        PurchaseStatus? purchaseStatus = null,
        TxStatus? txStatus = null,
        string? exceptionNames = null,
        decimal? amountPaid = null
    );

    Task<BattleTicketPurchaseLog> UpdateBattleTicketPurchaseLog(
        int purchaseLogId,
        Action<BattleTicketPurchaseLog> updateFields
    );

    Task<BattleTicketPurchaseLog> UpdateBattleTicketPurchaseLog(
        BattleTicketPurchaseLog purchaseLogId,
        Action<BattleTicketPurchaseLog> updateFields
    );

    Task<RefreshTicketPurchaseLog> UpdateRefreshTicketPurchaseLog(
        int purchaseLogId,
        Action<RefreshTicketPurchaseLog> updateFields
    );

    Task<RefreshTicketPurchaseLog> UpdateRefreshTicketPurchaseLog(
        RefreshTicketPurchaseLog purchaseLogId,
        Action<RefreshTicketPurchaseLog> updateFields
    );

    Task<RefreshTicketStatusPerRound> UpdateRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        Action<RefreshTicketStatusPerRound> updateFields
    );

    Task<RefreshTicketStatusPerRound> UpdateRefreshTicketStatusPerRound(
        RefreshTicketStatusPerRound refreshTicketStatusPerRound,
        Action<RefreshTicketStatusPerRound> updateFields
    );

    Task<BattleTicketStatusPerRound> UpdateBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        Action<BattleTicketStatusPerRound> updateFields
    );

    Task<BattleTicketStatusPerSeason> UpdateBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        Action<BattleTicketStatusPerSeason> updateFields
    );

    Task<BattleTicketStatusPerRound> UpdateBattleTicketStatusPerRound(
        BattleTicketStatusPerRound battleTicketStatusPerRound,
        Action<BattleTicketStatusPerRound> updateFields
    );

    Task<BattleTicketStatusPerSeason> UpdateBattleTicketStatusPerSeason(
        BattleTicketStatusPerSeason battleTicketStatusPerSeason,
        Action<BattleTicketStatusPerSeason> updateFields
    );

    Task<RefreshTicketUsageLog> AddRefreshTicketUsageLog(
        int refreshTicketStatusPerRoundId,
        List<int> specifiedOpponentIds
    );

    Task<BattleTicketUsageLog> AddBattleTicketUsageLog(
        int battleTicketStatusPerRoundId,
        int battleTicketStatusPerSeasonId,
        int battleId
    );

    Task<List<BattleTicketPurchaseLog>> GetInProgressBattleTicketPurchases(
        Address avatarAddress,
        int seasonId,
        int roundId
    );

    Task<List<RefreshTicketPurchaseLog>> GetInProgressRefreshTicketPurchases(
        Address avatarAddress,
        int seasonId,
        int roundId
    );

    Task<bool> DeductBattleTicket(
        int roundTicketStatusId,
        int seasonTicketStatusId,
        bool isVictory
    );

    Task<bool> TryDeductRefreshTicket(int refreshTicketStatusPerRoundId);


    Task<bool> TryUpdateBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    );

    Task<bool> TryUpdateBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    );

    Task<bool> TryUpdateRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    );
}

public class TicketRepository : ITicketRepository
{
    /// <summary>
    /// Statuses never listed for review: purchases still in progress or that bought tickets,
    /// and claims whose claimer made no payment to the ops address (the tx was signed by
    /// someone else, or the transfer went elsewhere). Anyone can produce those with any tx.
    /// </summary>
    private static readonly PurchaseStatus[] NotReviewedStatuses =
    {
        PurchaseStatus.PENDING,
        PurchaseStatus.TRACKING,
        PurchaseStatus.SUCCESS,
        PurchaseStatus.INVALID_SENDER,
        PurchaseStatus.INVALID_RECIPIENT,
    };

    private readonly ArenaDbContext _context;

    public TicketRepository(ArenaDbContext context)
    {
        _context = context;
    }

    public async Task<BattleTicketStatusPerSeason?> GetBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress
    )
    {
        return await _context
            .BattleTicketStatusesPerSeason.Include(bts => bts.BattleTicketPolicy)
            .SingleOrDefaultAsync(bts =>
                bts.SeasonId == seasonId && bts.AvatarAddress == avatarAddress
            );
    }

    public async Task<BattleTicketStatusPerRound?> GetBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress
    )
    {
        return await _context
            .BattleTicketStatusesPerRound.Include(bts => bts.BattleTicketPolicy)
            .SingleOrDefaultAsync(bts =>
                bts.RoundId == roundId && bts.AvatarAddress == avatarAddress
            );
    }

    public async Task<RefreshTicketStatusPerRound?> GetRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress
    )
    {
        return await _context
            .RefreshTicketStatusesPerRound.Include(bts => bts.RefreshTicketPolicy)
            .SingleOrDefaultAsync(bts =>
                bts.RoundId == roundId && bts.AvatarAddress == avatarAddress
            );
    }

    public async Task<BattleTicketPurchaseLog> AddBattleTicketPurchaseLog(
        int seasonId,
        int roundId,
        Address avatarAddress,
        TxId txId,
        int purchaseCount
    )
    {
        var battleTicketPurchaseLog = await _context.BattleTicketPurchaseLogs.AddAsync(
            new BattleTicketPurchaseLog
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                RoundId = roundId,
                PurchaseStatus = PurchaseStatus.PENDING,
                TxId = txId,
                TxStatus = null,
                PurchaseCount = purchaseCount,
            }
        );
        await _context.SaveChangesAsync();
        return battleTicketPurchaseLog.Entity;
    }

    public async Task<RefreshTicketPurchaseLog> AddRefreshTicketPurchaseLog(
        int seasonId,
        int roundId,
        Address avatarAddress,
        TxId txId,
        int purchaseCount
    )
    {
        var refreshTicketPurchaseLog = await _context.RefreshTicketPurchaseLogs.AddAsync(
            new RefreshTicketPurchaseLog
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                RoundId = roundId,
                PurchaseStatus = PurchaseStatus.PENDING,
                TxId = txId,
                TxStatus = null,
                PurchaseCount = purchaseCount,
            }
        );
        await _context.SaveChangesAsync();
        return refreshTicketPurchaseLog.Entity;
    }

    public async Task<BattleTicketPurchaseLog?> GetBattleTicketPurchaseLogById(int purchaseLogId)
    {
        return await _context.BattleTicketPurchaseLogs.SingleOrDefaultAsync(btpl =>
            btpl.Id == purchaseLogId
        );
    }

    public async Task<UsedTicketPurchaseTx?> GetUsedTicketPurchaseTx(TxId txId)
    {
        return await _context
            .UsedTicketPurchaseTxs.AsNoTracking()
            .SingleOrDefaultAsync(u => u.TxId == txId);
    }

    public async Task<bool> TryUseTicketPurchaseTx(
        TxId txId,
        TicketPurchaseType ticketType,
        int purchaseLogId,
        Address avatarAddress,
        PurchaseStatus outcome
    )
    {
        // ON CONFLICT DO NOTHING instead of catching a unique violation: a violation would
        // abort the caller's transaction, while this leaves it usable and reports 0 rows.
        var rows = await _context.Database.ExecuteSqlInterpolatedAsync(
            $@"INSERT INTO used_ticket_purchase_txs
                   (tx_id, ticket_type, purchase_log_id, avatar_address, outcome, created_at)
               VALUES ({txId.ToHex().ToLower()}, {(int)ticketType}, {purchaseLogId},
                       {avatarAddress.ToHex().ToLower()}, {(int)outcome}, {DateTime.UtcNow})
               ON CONFLICT (tx_id) DO NOTHING"
        );
        return rows == 1;
    }

    public async Task<UsedTicketPurchaseTx?> FindSuccessfulPurchaseWithTx(
        TxId txId,
        TicketPurchaseType exceptType,
        int exceptPurchaseLogId
    )
    {
        var battle = await _context
            .BattleTicketPurchaseLogs.AsNoTracking()
            .Where(l =>
                l.TxId == txId
                && l.PurchaseStatus == PurchaseStatus.SUCCESS
                && !(exceptType == TicketPurchaseType.BATTLE && l.Id == exceptPurchaseLogId)
            )
            .OrderBy(l => l.Id)
            .FirstOrDefaultAsync();
        if (battle is not null)
        {
            return AsUsedTx(battle, TicketPurchaseType.BATTLE);
        }

        var refresh = await _context
            .RefreshTicketPurchaseLogs.AsNoTracking()
            .Where(l =>
                l.TxId == txId
                && l.PurchaseStatus == PurchaseStatus.SUCCESS
                && !(exceptType == TicketPurchaseType.REFRESH && l.Id == exceptPurchaseLogId)
            )
            .OrderBy(l => l.Id)
            .FirstOrDefaultAsync();
        return refresh is null ? null : AsUsedTx(refresh, TicketPurchaseType.REFRESH);

        static UsedTicketPurchaseTx AsUsedTx(
            Models.Ticket.TicketPurchaseLog log,
            TicketPurchaseType type
        ) =>
            new()
            {
                TxId = log.TxId,
                TicketType = type,
                PurchaseLogId = log.Id,
                AvatarAddress = log.AvatarAddress,
                Outcome = PurchaseStatus.SUCCESS,
                CreatedAt = log.UpdatedAt,
            };
    }

    public async Task<TicketPurchaseReviewResult> MarkTicketPurchaseReviewedAsync(
        TicketPurchaseType ticketType,
        int purchaseLogId
    )
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();

        Models.Ticket.TicketPurchaseLog? log =
            ticketType == TicketPurchaseType.BATTLE
                ? await _context
                    .BattleTicketPurchaseLogs.AsNoTracking()
                    .SingleOrDefaultAsync(l => l.Id == purchaseLogId)
                : await _context
                    .RefreshTicketPurchaseLogs.AsNoTracking()
                    .SingleOrDefaultAsync(l => l.Id == purchaseLogId);
        if (log is null)
        {
            return TicketPurchaseReviewResult.NotFound;
        }

        if (
            log.PurchaseStatus
            is PurchaseStatus.INSUFFICIENT_PAYMENT
                or PurchaseStatus.NO_REMAINING_PURCHASE_COUNT
                or PurchaseStatus.DUPLICATE_TRANSACTION
        )
        {
            if (await FindSuccessfulPurchaseWithTx(log.TxId, ticketType, log.Id) is not null)
            {
                return TicketPurchaseReviewResult.TxBoughtTickets;
            }

            // Reserve the tx for this purchase. A failed log from before the used-tx table
            // has no record yet; afterwards the tx can neither buy tickets nor be refunded
            // through another log.
            await TryUseTicketPurchaseTx(
                log.TxId,
                ticketType,
                log.Id,
                log.AvatarAddress,
                log.PurchaseStatus
            );
            var used = (await GetUsedTicketPurchaseTx(log.TxId))!;
            if (used.Outcome == PurchaseStatus.SUCCESS)
            {
                return TicketPurchaseReviewResult.TxBoughtTickets;
            }

            if (used.TicketType != ticketType || used.PurchaseLogId != log.Id)
            {
                return TicketPurchaseReviewResult.TxSettledByAnotherPurchase;
            }
        }

        var now = DateTime.UtcNow;
        if (ticketType == TicketPurchaseType.BATTLE)
        {
            await _context
                .BattleTicketPurchaseLogs.Where(l => l.Id == purchaseLogId)
                .ExecuteUpdateAsync(setters =>
                    setters.SetProperty(l => l.Reviewed, true).SetProperty(l => l.UpdatedAt, now)
                );
        }
        else
        {
            await _context
                .RefreshTicketPurchaseLogs.Where(l => l.Id == purchaseLogId)
                .ExecuteUpdateAsync(setters =>
                    setters.SetProperty(l => l.Reviewed, true).SetProperty(l => l.UpdatedAt, now)
                );
        }

        await transaction.CommitAsync();
        return TicketPurchaseReviewResult.Reviewed;
    }

    public async Task SetUsedTicketPurchaseTxOutcome(TxId txId, PurchaseStatus outcome)
    {
        await _context
            .UsedTicketPurchaseTxs.Where(u => u.TxId == txId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.Outcome, outcome));
    }

    public async Task<bool> TryUpdateInProgressBattleTicketPurchaseLog(
        int purchaseLogId,
        PurchaseStatus? purchaseStatus = null,
        TxStatus? txStatus = null,
        string? exceptionNames = null,
        decimal? amountPaid = null
    )
    {
        var now = DateTime.UtcNow;
        var rows = await _context
            .BattleTicketPurchaseLogs.Where(l =>
                l.Id == purchaseLogId
                && (
                    l.PurchaseStatus == PurchaseStatus.PENDING
                    || l.PurchaseStatus == PurchaseStatus.TRACKING
                )
            )
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(l => l.PurchaseStatus, l => purchaseStatus ?? l.PurchaseStatus)
                    .SetProperty(l => l.TxStatus, l => txStatus ?? l.TxStatus)
                    .SetProperty(l => l.ExceptionNames, l => exceptionNames ?? l.ExceptionNames)
                    .SetProperty(l => l.AmountPaid, l => amountPaid ?? l.AmountPaid)
                    .SetProperty(l => l.UpdatedAt, now)
            );
        return rows > 0;
    }

    public async Task<bool> TryUpdateInProgressRefreshTicketPurchaseLog(
        int purchaseLogId,
        PurchaseStatus? purchaseStatus = null,
        TxStatus? txStatus = null,
        string? exceptionNames = null,
        decimal? amountPaid = null
    )
    {
        var now = DateTime.UtcNow;
        var rows = await _context
            .RefreshTicketPurchaseLogs.Where(l =>
                l.Id == purchaseLogId
                && (
                    l.PurchaseStatus == PurchaseStatus.PENDING
                    || l.PurchaseStatus == PurchaseStatus.TRACKING
                )
            )
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(l => l.PurchaseStatus, l => purchaseStatus ?? l.PurchaseStatus)
                    .SetProperty(l => l.TxStatus, l => txStatus ?? l.TxStatus)
                    .SetProperty(l => l.ExceptionNames, l => exceptionNames ?? l.ExceptionNames)
                    .SetProperty(l => l.AmountPaid, l => amountPaid ?? l.AmountPaid)
                    .SetProperty(l => l.UpdatedAt, now)
            );
        return rows > 0;
    }

    public async Task<BattleTicketPurchaseLog> UpdateBattleTicketPurchaseLog(
        int purchaseLogId,
        Action<BattleTicketPurchaseLog> updateFields
    )
    {
        var battleTicketPurchaseLog = await GetBattleTicketPurchaseLogById(purchaseLogId);

        if (battleTicketPurchaseLog is null)
        {
            throw new ArgumentException($"Notfound battleTicketPurchaseLog {purchaseLogId}");
        }

        return await UpdateBattleTicketPurchaseLog(battleTicketPurchaseLog, updateFields);
    }

    public async Task<BattleTicketPurchaseLog> UpdateBattleTicketPurchaseLog(
        BattleTicketPurchaseLog purchaseLog,
        Action<BattleTicketPurchaseLog> updateFields
    )
    {
        updateFields(purchaseLog);

        purchaseLog.UpdatedAt = DateTime.UtcNow;

        _context.BattleTicketPurchaseLogs.Update(purchaseLog);
        await _context.SaveChangesAsync();

        return purchaseLog;
    }

    public async Task<RefreshTicketPurchaseLog> UpdateRefreshTicketPurchaseLog(
        int purchaseLogId,
        Action<RefreshTicketPurchaseLog> updateFields
    )
    {
        var refreshTicketPurchaseLog = await GetRefreshTicketPurchaseLogById(purchaseLogId);

        if (refreshTicketPurchaseLog is null)
        {
            throw new ArgumentException($"Notfound refreshTicketPurchaseLog {purchaseLogId}");
        }

        return await UpdateRefreshTicketPurchaseLog(refreshTicketPurchaseLog, updateFields);
    }

    public async Task<RefreshTicketPurchaseLog> UpdateRefreshTicketPurchaseLog(
        RefreshTicketPurchaseLog purchaseLog,
        Action<RefreshTicketPurchaseLog> updateFields
    )
    {
        updateFields(purchaseLog);

        purchaseLog.UpdatedAt = DateTime.UtcNow;

        _context.RefreshTicketPurchaseLogs.Update(purchaseLog);
        await _context.SaveChangesAsync();

        return purchaseLog;
    }

    public async Task<RefreshTicketStatusPerRound> AddRefreshTicketStatusPerRound(
        int seasonId,
        int roundId,
        Address avatarAddress,
        int refreshTicketPolicyId,
        int remainingCount,
        int usedCount,
        int purchaseCount
    )
    {
        var refreshTicketStatusPerRound = await _context.RefreshTicketStatusesPerRound.AddAsync(
            new RefreshTicketStatusPerRound
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                RoundId = roundId,
                RefreshTicketPolicyId = refreshTicketPolicyId,
                RemainingCount = remainingCount,
                UsedCount = usedCount,
                PurchaseCount = purchaseCount
            }
        );
        await _context.SaveChangesAsync();
        return refreshTicketStatusPerRound.Entity;
    }

    public async Task<BattleTicketStatusPerRound> AddBattleTicketStatusPerRound(
        int seasonId,
        int roundId,
        Address avatarAddress,
        int battleTicketPolicyId,
        int remainingCount,
        int usedCount,
        int purchaseCount
    )
    {
        var battleTicketStatusPerRound = await _context.BattleTicketStatusesPerRound.AddAsync(
            new BattleTicketStatusPerRound
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                RoundId = roundId,
                BattleTicketPolicyId = battleTicketPolicyId,
                RemainingCount = remainingCount,
                UsedCount = usedCount,
                PurchaseCount = purchaseCount
            }
        );
        await _context.SaveChangesAsync();
        return battleTicketStatusPerRound.Entity;
    }

    public async Task<BattleTicketStatusPerSeason> AddBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        int battleTicketPolicyId,
        int usedCount,
        int purchaseCount
    )
    {
        var battleTicketStatusPerSeason = await _context.BattleTicketStatusesPerSeason.AddAsync(
            new BattleTicketStatusPerSeason
            {
                AvatarAddress = avatarAddress,
                SeasonId = seasonId,
                BattleTicketPolicyId = battleTicketPolicyId,
                UsedCount = usedCount,
                PurchaseCount = purchaseCount
            }
        );
        await _context.SaveChangesAsync();
        return battleTicketStatusPerSeason.Entity;
    }

    public async Task<RefreshTicketStatusPerRound> UpdateRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        Action<RefreshTicketStatusPerRound> updateFields
    )
    {
        var refreshTicketStatusPerRound = await GetRefreshTicketStatusPerRound(
            roundId,
            avatarAddress
        );

        if (refreshTicketStatusPerRound is null)
        {
            throw new ArgumentException(
                $"RefreshTicketStatusPerRound not found for roundId {roundId} and avatarAddress {avatarAddress}"
            );
        }

        return await UpdateRefreshTicketStatusPerRound(refreshTicketStatusPerRound, updateFields);
    }

    public async Task<RefreshTicketStatusPerRound> UpdateRefreshTicketStatusPerRound(
        RefreshTicketStatusPerRound refreshTicketStatusPerRound,
        Action<RefreshTicketStatusPerRound> updateFields
    )
    {
        updateFields(refreshTicketStatusPerRound);

        refreshTicketStatusPerRound.UpdatedAt = DateTime.UtcNow;

        _context.RefreshTicketStatusesPerRound.Update(refreshTicketStatusPerRound);
        await _context.SaveChangesAsync();

        return refreshTicketStatusPerRound;
    }

    public async Task<BattleTicketStatusPerRound> UpdateBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        Action<BattleTicketStatusPerRound> updateFields
    )
    {
        var battleTicketStatusPerRound = await GetBattleTicketStatusPerRound(
            roundId,
            avatarAddress
        );

        if (battleTicketStatusPerRound is null)
        {
            throw new ArgumentException(
                $"BattleTicketStatusPerRound not found for roundId {roundId} and avatarAddress {avatarAddress}"
            );
        }

        return await UpdateBattleTicketStatusPerRound(battleTicketStatusPerRound, updateFields);
    }

    public async Task<BattleTicketStatusPerSeason> UpdateBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        Action<BattleTicketStatusPerSeason> updateFields
    )
    {
        var battleTicketStatusPerSeason = await GetBattleTicketStatusPerSeason(
            seasonId,
            avatarAddress
        );

        if (battleTicketStatusPerSeason is null)
        {
            throw new ArgumentException(
                $"BattleTicketStatusPerSeason not found for seasonId {seasonId} and avatarAddress {avatarAddress}"
            );
        }

        return await UpdateBattleTicketStatusPerSeason(battleTicketStatusPerSeason, updateFields);
    }

    public async Task<RefreshTicketPurchaseLog?> GetRefreshTicketPurchaseLogById(int purchaseLogId)
    {
        return await _context.RefreshTicketPurchaseLogs.SingleOrDefaultAsync(rtpl =>
            rtpl.Id == purchaseLogId
        );
    }

    public async Task<RefreshTicketUsageLog> AddRefreshTicketUsageLog(
        int refreshTicketStatusPerRoundId,
        List<int> specifiedOpponentIds
    )
    {
        var refreshTicketUsageLog = await _context.RefreshTicketUsageLogs.AddAsync(
            new RefreshTicketUsageLog
            {
                RefreshTicketStatusPerRoundId = refreshTicketStatusPerRoundId,
                SpecifiedOpponentIds = specifiedOpponentIds
            }
        );
        await _context.SaveChangesAsync();
        return refreshTicketUsageLog.Entity;
    }

    public async Task<BattleTicketUsageLog> AddBattleTicketUsageLog(
        int battleTicketStatusPerRoundId,
        int battleTicketStatusPerSeasonId,
        int battleId
    )
    {
        var battleTicketUsageLog = await _context.BattleTicketUsageLogs.AddAsync(
            new BattleTicketUsageLog
            {
                BattleTicketStatusPerSeasonId = battleTicketStatusPerSeasonId,
                BattleTicketStatusPerRoundId = battleTicketStatusPerRoundId,
                BattleId = battleId
            }
        );
        await _context.SaveChangesAsync();
        return battleTicketUsageLog.Entity;
    }

    public async Task<BattleTicketStatusPerRound> UpdateBattleTicketStatusPerRound(
        BattleTicketStatusPerRound battleTicketStatusPerRound,
        Action<BattleTicketStatusPerRound> updateFields
    )
    {
        updateFields(battleTicketStatusPerRound);

        battleTicketStatusPerRound.UpdatedAt = DateTime.UtcNow;

        _context.BattleTicketStatusesPerRound.Update(battleTicketStatusPerRound);
        await _context.SaveChangesAsync();

        return battleTicketStatusPerRound;
    }

    public async Task<BattleTicketStatusPerSeason> UpdateBattleTicketStatusPerSeason(
        BattleTicketStatusPerSeason battleTicketStatusPerSeason,
        Action<BattleTicketStatusPerSeason> updateFields
    )
    {
        updateFields(battleTicketStatusPerSeason);

        battleTicketStatusPerSeason.UpdatedAt = DateTime.UtcNow;

        _context.BattleTicketStatusesPerSeason.Update(battleTicketStatusPerSeason);
        await _context.SaveChangesAsync();

        return battleTicketStatusPerSeason;
    }

    public async Task<List<BattleTicketPurchaseLog>> GetInProgressBattleTicketPurchases(
        Address avatarAddress,
        int seasonId,
        int roundId
    )
    {
        var fiveMinutesAgo = DateTime.UtcNow.AddMinutes(-5);

        var purchases = await _context
            .BattleTicketPurchaseLogs.Where(l =>
                l.AvatarAddress == avatarAddress
                && l.SeasonId == seasonId
                && l.RoundId == roundId
                && l.CreatedAt >= fiveMinutesAgo
                && (
                    l.PurchaseStatus == PurchaseStatus.PENDING
                    || l.PurchaseStatus == PurchaseStatus.TRACKING
                )
            )
            .ToListAsync();

        return purchases;
    }

    public async Task<List<RefreshTicketPurchaseLog>> GetInProgressRefreshTicketPurchases(
        Address avatarAddress,
        int seasonId,
        int roundId
    )
    {
        var fiveMinutesAgo = DateTime.UtcNow.AddMinutes(-5);

        var purchases = await _context
            .RefreshTicketPurchaseLogs.Where(l =>
                l.AvatarAddress == avatarAddress
                && l.SeasonId == seasonId
                && l.RoundId == roundId
                && l.CreatedAt >= fiveMinutesAgo
                && (
                    l.PurchaseStatus == PurchaseStatus.PENDING
                    || l.PurchaseStatus == PurchaseStatus.TRACKING
                )
            )
            .ToListAsync();

        return purchases;
    }

    public async Task<List<BattleTicketPurchaseLog>> GetUnReviewedBattleTicketPurchasesAsync()
    {
        return await _context
            .BattleTicketPurchaseLogs.Where(log =>
                !NotReviewedStatuses.Contains(log.PurchaseStatus)
                && log.Reviewed == null
                // The tx bought tickets, through this or another purchase log.
                && !_context.BattleTicketPurchaseLogs.Any(o =>
                    o.TxId == log.TxId && o.PurchaseStatus == PurchaseStatus.SUCCESS
                )
                && !_context.RefreshTicketPurchaseLogs.Any(o =>
                    o.TxId == log.TxId && o.PurchaseStatus == PurchaseStatus.SUCCESS
                )
                // The tx settled a purchase other than this one, which is the one to review.
                && !_context.UsedTicketPurchaseTxs.Any(u =>
                    u.TxId == log.TxId
                    && (
                        u.Outcome == PurchaseStatus.SUCCESS
                        || u.TicketType != TicketPurchaseType.BATTLE
                        || u.PurchaseLogId != log.Id
                    )
                )
                // A tx without a used-tx record, i.e. only failed logs from before that table,
                // is listed once: through its earliest such log, by creation time, battle
                // before refresh on a tie, then by id.
                && (
                    _context.UsedTicketPurchaseTxs.Any(u => u.TxId == log.TxId)
                    || !(
                        _context.BattleTicketPurchaseLogs.Any(o =>
                            o.TxId == log.TxId
                            && o.Reviewed == null
                            && !NotReviewedStatuses.Contains(o.PurchaseStatus)
                            && (
                                o.CreatedAt < log.CreatedAt
                                    || (o.CreatedAt == log.CreatedAt && o.Id < log.Id)
                            )
                        )
                        || _context.RefreshTicketPurchaseLogs.Any(o =>
                            o.TxId == log.TxId
                            && o.Reviewed == null
                            && !NotReviewedStatuses.Contains(o.PurchaseStatus)
                            && (
                                o.CreatedAt < log.CreatedAt
                            )
                        )
                    )
                )
            )
            .ToListAsync();
    }

    public async Task<List<RefreshTicketPurchaseLog>> GetUnReviewedRefreshTicketPurchasesAsync()
    {
        return await _context
            .RefreshTicketPurchaseLogs.Where(log =>
                !NotReviewedStatuses.Contains(log.PurchaseStatus)
                && log.Reviewed == null
                // The tx bought tickets, through this or another purchase log.
                && !_context.BattleTicketPurchaseLogs.Any(o =>
                    o.TxId == log.TxId && o.PurchaseStatus == PurchaseStatus.SUCCESS
                )
                && !_context.RefreshTicketPurchaseLogs.Any(o =>
                    o.TxId == log.TxId && o.PurchaseStatus == PurchaseStatus.SUCCESS
                )
                // The tx settled a purchase other than this one, which is the one to review.
                && !_context.UsedTicketPurchaseTxs.Any(u =>
                    u.TxId == log.TxId
                    && (
                        u.Outcome == PurchaseStatus.SUCCESS
                        || u.TicketType != TicketPurchaseType.REFRESH
                        || u.PurchaseLogId != log.Id
                    )
                )
                // A tx without a used-tx record, i.e. only failed logs from before that table,
                // is listed once: through its earliest such log, by creation time, battle
                // before refresh on a tie, then by id.
                && (
                    _context.UsedTicketPurchaseTxs.Any(u => u.TxId == log.TxId)
                    || !(
                        _context.BattleTicketPurchaseLogs.Any(o =>
                            o.TxId == log.TxId
                            && o.Reviewed == null
                            && !NotReviewedStatuses.Contains(o.PurchaseStatus)
                            && (
                                o.CreatedAt <= log.CreatedAt
                            )
                        )
                        || _context.RefreshTicketPurchaseLogs.Any(o =>
                            o.TxId == log.TxId
                            && o.Reviewed == null
                            && !NotReviewedStatuses.Contains(o.PurchaseStatus)
                            && (
                                o.CreatedAt < log.CreatedAt
                                    || (o.CreatedAt == log.CreatedAt && o.Id < log.Id)
                            )
                        )
                    )
                )
            )
            .ToListAsync();
    }

    public async Task<bool> DeductBattleTicket(
        int roundTicketStatusId,
        int seasonTicketStatusId,
        bool isVictory
    )
    {
        var roundTicketUpdateCount = await _context.BattleTicketStatusesPerRound
            .Where(status => status.Id == roundTicketStatusId)
            .ExecuteUpdateAsync(status => status
                .SetProperty(x => x.RemainingCount, x => x.RemainingCount - 1)
                .SetProperty(x => x.UsedCount, x => x.UsedCount + 1)
                .SetProperty(x => x.WinCount, x => x.WinCount + (isVictory ? 1 : 0))
                .SetProperty(x => x.LoseCount, x => x.LoseCount + (isVictory ? 0 : 1))
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
            );

        if (roundTicketUpdateCount < 1)
        {
            return false;
        }

        var seasonTicketUpdateCount = await _context.BattleTicketStatusesPerSeason
            .Where(status => status.Id == seasonTicketStatusId)
            .ExecuteUpdateAsync(status => status
                .SetProperty(x => x.UsedCount, x => x.UsedCount + 1)
                .SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
            );

        if (seasonTicketUpdateCount > 0)
        {
            return true;
        }

        return false;
    }

    public async Task<bool> TryDeductRefreshTicket(int refreshTicketStatusPerRoundId)
    {
        var rowsAffected = await _context.RefreshTicketStatusesPerRound
            .Where(rts => rts.Id == refreshTicketStatusPerRoundId && rts.RemainingCount > 0)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(rts => rts.RemainingCount, rts => rts.RemainingCount - 1)
                .SetProperty(rts => rts.UsedCount, rts => rts.UsedCount + 1)
                .SetProperty(rts => rts.UpdatedAt, DateTime.UtcNow));

        return rowsAffected > 0;
    }

    public async Task<bool> TryUpdateBattleTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    )
    {
        var rowsAffected = await _context.BattleTicketStatusesPerRound
            .Where(bts => 
                bts.RoundId == roundId && 
                bts.AvatarAddress == avatarAddress &&
                bts.PurchaseCount + purchaseCount <= maxPurchasableTickets)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(bts => bts.RemainingCount, bts => bts.RemainingCount + purchaseCount)
                .SetProperty(bts => bts.PurchaseCount, bts => bts.PurchaseCount + purchaseCount)
                .SetProperty(bts => bts.UpdatedAt, DateTime.UtcNow));

        return rowsAffected > 0;
    }

    public async Task<bool> TryUpdateBattleTicketStatusPerSeason(
        int seasonId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    )
    {
        var rowsAffected = await _context.BattleTicketStatusesPerSeason
            .Where(bts => 
                bts.SeasonId == seasonId && 
                bts.AvatarAddress == avatarAddress &&
                bts.PurchaseCount + purchaseCount <= maxPurchasableTickets)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(bts => bts.PurchaseCount, bts => bts.PurchaseCount + purchaseCount)
                .SetProperty(bts => bts.UpdatedAt, DateTime.UtcNow));

        return rowsAffected > 0;
    }

    public async Task<bool> TryUpdateRefreshTicketStatusPerRound(
        int roundId,
        Address avatarAddress,
        int purchaseCount,
        int maxPurchasableTickets
    )
    {
        var rowsAffected = await _context.RefreshTicketStatusesPerRound
            .Where(rts => 
                rts.RoundId == roundId && 
                rts.AvatarAddress == avatarAddress &&
                rts.PurchaseCount + purchaseCount <= maxPurchasableTickets)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(rts => rts.RemainingCount, rts => rts.RemainingCount + purchaseCount)
                .SetProperty(rts => rts.PurchaseCount, rts => rts.PurchaseCount + purchaseCount)
                .SetProperty(rts => rts.UpdatedAt, DateTime.UtcNow));

        return rowsAffected > 0;
    }
}
