using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using ArenaService.ActionValues;
using ArenaService.Client;
using ArenaService.Extensions;
using ArenaService.Options;
using ArenaService.Services;
using ArenaService.Shared.Data;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.BattleTicket;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using ArenaService.Utils;
using Bencodex;
using Bencodex.Types;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ArenaService.Worker;

public class PurchaseBattleTicketProcessor
{
    private readonly Address _recipientAddress;
    private readonly Codec Codec = new();
    private readonly ILogger<PurchaseBattleTicketProcessor> _logger;
    private readonly IHeadlessClient _client;
    private readonly ITicketRepository _ticketRepo;
    private readonly ISeasonRepository _seasonRepo;
    private readonly ITxTrackingService _txTrackingService;
    private readonly IGoldCurrencyProvider _goldCurrencyProvider;
    private readonly ArenaDbContext _dbContext;

    public PurchaseBattleTicketProcessor(
        ILogger<PurchaseBattleTicketProcessor> logger,
        IHeadlessClient client,
        ITicketRepository ticketRepo,
        ISeasonRepository seasonRepo,
        ITxTrackingService txTrackingService,
        IGoldCurrencyProvider goldCurrencyProvider,
        IOptions<OpsConfigOptions> options,
        ArenaDbContext dbContext
    )
    {
        _logger = logger;
        _client = client;
        _ticketRepo = ticketRepo;
        _seasonRepo = seasonRepo;
        _txTrackingService = txTrackingService;
        _goldCurrencyProvider = goldCurrencyProvider;
        _recipientAddress = new Address(options.Value.RecipientAddress);
        _dbContext = dbContext;
    }

    public async Task<string> ProcessAsync(int purchaseLogId)
    {
        string processResult = "before track";

        var purchaseLog = await _ticketRepo.GetBattleTicketPurchaseLogById(purchaseLogId);

        if (purchaseLog is null)
        {
            return $"Not found purchase log {purchaseLogId}";
        }

        // Hangfire can run a job again, e.g. on retry or after a worker restart. Only a log
        // that has not reached a final status is processed.
        if (
            purchaseLog.PurchaseStatus
            is not (PurchaseStatus.PENDING or PurchaseStatus.TRACKING)
        )
        {
            return $"Already processed: {purchaseLog.PurchaseStatus}";
        }

        var season = await _seasonRepo.GetSeasonAsync(
            purchaseLog.SeasonId,
            q => q.Include(s => s.BattleTicketPolicy)
        );

        // The purchase limit, the payment and whether the tx was already used are all
        // checked once the payer is confirmed, when the purchase is settled (see
        // SettlePaymentAsync). Other claims of the same tx, in flight or rejected,
        // therefore never block this one, and a claim by anyone but the payer ends as
        // INVALID_SENDER, never as a duplicate.
        if (!await UpdateInProgressAsync(purchaseLog, PurchaseStatus.TRACKING))
        {
            return "Already processed";
        }

        await _txTrackingService.TrackTransactionAsync(
            purchaseLog.TxId,
            async status =>
            {
                await UpdateInProgressAsync(purchaseLog, txStatus: status.ToModelTxStatus());
            },
            async successResponse =>
            {
                var (taActionValue, txSigner) = await FetchAndSearchTransferAssetAction(
                    purchaseLog.TxId
                );

                if (taActionValue is null)
                {
                    await UpdateInProgressAsync(
                        purchaseLog,
                        PurchaseStatus.NOT_FOUND_TRANSFER_ASSETS_ACTION
                    );
                    processResult = $"Not found tx for {purchaseLog.TxId}";
                    return;
                }

                var payer = TicketPaymentValidator.ValidatePayer(
                    taActionValue,
                    txSigner,
                    purchaseLog.AvatarAddress,
                    _recipientAddress
                );
                if (payer != TicketPaymentValidationResult.Valid)
                {
                    // Not a payment by the purchaser to the ops address. The tx is not marked
                    // as used, so such a claim can never take a tx away from its payer. Why
                    // it was rejected is kept in ExceptionNames, which the back office shows.
                    var (status, reason) =
                        payer == TicketPaymentValidationResult.InvalidRecipient
                            ? (
                                PurchaseStatus.INVALID_RECIPIENT,
                                $"InvalidRecipient: sent to {taActionValue.Recipient}"
                            )
                            : (
                                PurchaseStatus.INVALID_SENDER,
                                $"InvalidSender: tx signer {txSigner}, transfer sender {taActionValue.Sender}"
                            );
                    await UpdateInProgressAsync(purchaseLog, status, exceptionNames: reason);
                    processResult = reason;
                    return;
                }

                var goldCurrency = await _goldCurrencyProvider.GetGoldCurrencyAsync();
                processResult = await SettlePaymentAsync(
                    season,
                    purchaseLog,
                    taActionValue,
                    goldCurrency
                );
            },
            async failureResponse =>
            {
                await UpdateInProgressAsync(
                    purchaseLog,
                    PurchaseStatus.TX_FAILED,
                    Shared.Models.Enums.TxStatus.FAILURE,
                    failureResponse.ExceptionNames is not null
                        ? string.Join(", ", failureResponse.ExceptionNames)
                        : null
                );
                processResult = "tx failed";
            },
            txId =>
            {
                throw new TimeoutException($"Transaction timed out for ID: {txId}");
            }
        );

        return processResult;
    }

    private async Task<(
        TransferAssetsActionValue? ActionValue,
        Address Signer
    )> FetchAndSearchTransferAssetAction(TxId txId)
    {
        var txResponse = await RetryUtility.RetryAsync(
            async () =>
            {
                var txResponse = await _client.GetTx.ExecuteAsync(txId.ToString());

                if (txResponse.Data is null || txResponse.Data!.Transaction.GetTx is null)
                {
                    _logger.LogInformation("Transaction result is null. Retrying...");
                    return null;
                }

                return txResponse;
            },
            maxAttempts: 5,
            delayMilliseconds: 2000,
            successCondition: txResponse => txResponse != null,
            onRetry: attempt =>
            {
                _logger.LogDebug($"Retry attempt {attempt}: txResponse is null, retrying...");
            }
        );

        var tx = txResponse!.Data!.Transaction.GetTx!;
        var signer = new Address(tx.Signer);

        foreach (var actionResponse in tx.Actions)
        {
            var action = Codec.Decode(Convert.FromHexString(actionResponse!.Raw));

            if (TransferAssetsActionParser.TryParseActionPayload(action, out var taActionValue))
            {
                return (taActionValue, signer);
            }
            else
            {
                continue;
            }
        }

        return (null, signer);
    }

    private static string DescribeUsedTx(UsedTicketPurchaseTx? usedTx) =>
        usedTx is null
            ? "DuplicateTransaction: tx already used"
            : $"DuplicateTransaction: tx already used by {usedTx.TicketType} purchase log "
                + $"{usedTx.PurchaseLogId} ({usedTx.Outcome})";

    private static bool IsUsedBy(
        UsedTicketPurchaseTx usedTx,
        BattleTicketPurchaseLog purchaseLog
    ) =>
        usedTx.TicketType == TicketPurchaseType.BATTLE && usedTx.PurchaseLogId == purchaseLog.Id;

    private async Task<decimal> CalcRequiredAmount(
        Season season,
        Address avatarAddress,
        int purchaseCount
    )
    {
        var requiredAmount = 0m;

        var battleTicketStatusPerSeason = await _ticketRepo.GetBattleTicketStatusPerSeason(
            season.Id,
            avatarAddress
        );
        var purchasedCount = battleTicketStatusPerSeason is null
            ? 0
            : battleTicketStatusPerSeason.PurchaseCount;

        for (int i = 0; i < purchaseCount; i++)
        {
            requiredAmount += season.BattleTicketPolicy.GetPrice(purchasedCount + i);
        }

        return requiredAmount;
    }

    private async Task<bool> UpdateTicket(Season season, BattleTicketPurchaseLog purchaseLog)
    {
        var existBattleTicketStatusPerRound = await _ticketRepo.GetBattleTicketStatusPerRound(
            purchaseLog.RoundId,
            purchaseLog.AvatarAddress
        );

        if (existBattleTicketStatusPerRound is null)
        {
            await _ticketRepo.AddBattleTicketStatusPerRound(
                purchaseLog.SeasonId,
                purchaseLog.RoundId,
                purchaseLog.AvatarAddress,
                season.BattleTicketPolicyId,
                season.BattleTicketPolicy.DefaultTicketsPerRound + purchaseLog.PurchaseCount,
                0,
                purchaseLog.PurchaseCount
            );
        }
        else
        {
            var roundUpdated = await _ticketRepo.TryUpdateBattleTicketStatusPerRound(
                purchaseLog.RoundId,
                purchaseLog.AvatarAddress,
                purchaseLog.PurchaseCount,
                season.BattleTicketPolicy.MaxPurchasableTicketsPerRound
            );

            if (!roundUpdated)
            {
                return false;
            }
        }

        var existBattleTicketStatusPerSeason = await _ticketRepo.GetBattleTicketStatusPerSeason(
            purchaseLog.SeasonId,
            purchaseLog.AvatarAddress
        );

        if (existBattleTicketStatusPerSeason is null)
        {
            await _ticketRepo.AddBattleTicketStatusPerSeason(
                purchaseLog.SeasonId,
                purchaseLog.AvatarAddress,
                season.BattleTicketPolicyId,
                0,
                purchaseLog.PurchaseCount
            );
        }
        else
        {
            var seasonUpdated = await _ticketRepo.TryUpdateBattleTicketStatusPerSeason(
                purchaseLog.SeasonId,
                purchaseLog.AvatarAddress,
                purchaseLog.PurchaseCount,
                season.BattleTicketPolicy.MaxPurchasableTicketsPerSeason
            );

            if (!seasonUpdated)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether buying the log's tickets stays within the round and season purchase limits.
    /// The grant itself re-checks them with conditional updates (see UpdateTicket).
    /// </summary>
    private async Task<bool> WithinPurchaseLimitsAsync(
        Season season,
        BattleTicketPurchaseLog purchaseLog
    )
    {
        var perRound = await _ticketRepo.GetBattleTicketStatusPerRound(
            purchaseLog.RoundId,
            purchaseLog.AvatarAddress
        );
        var perSeason = await _ticketRepo.GetBattleTicketStatusPerSeason(
            purchaseLog.SeasonId,
            purchaseLog.AvatarAddress
        );
        var policy = season.BattleTicketPolicy;

        return (perRound?.PurchaseCount ?? 0) + purchaseLog.PurchaseCount
                <= policy.MaxPurchasableTicketsPerRound
            && (perSeason?.PurchaseCount ?? 0) + purchaseLog.PurchaseCount
                <= policy.MaxPurchasableTicketsPerSeason;
    }

    /// <summary>
    /// Settles a payment whose payer is confirmed. The outcome (tickets granted, a wrong
    /// currency or amount, or over the purchase limit) is written in one DB transaction
    /// together with the tx's used-tx record. A tx therefore settles exactly one purchase:
    /// any later claim of it is a duplicate, and if the purchase did not succeed it is the
    /// only one that may be refunded.
    /// </summary>
    private async Task<string> SettlePaymentAsync(
        Season season,
        BattleTicketPurchaseLog purchaseLog,
        TransferAssetsActionValue transfer,
        Currency goldCurrency
    )
    {
        const string grantSavepoint = "grant";
        PurchaseStatus outcome;
        string? reason = null;
        decimal? amountPaid = null;

        await using (
            var transaction = await _dbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted
            )
        )
        {
            if (await WithinPurchaseLimitsAsync(season, purchaseLog))
            {
                var requiredAmount = await CalcRequiredAmount(
                    season,
                    purchaseLog.AvatarAddress,
                    purchaseLog.PurchaseCount
                );
                var payment = TicketPaymentValidator.ValidatePayment(
                    transfer,
                    goldCurrency,
                    requiredAmount
                );
                if (payment == TicketPaymentValidationResult.Valid)
                {
                    outcome = PurchaseStatus.SUCCESS;
                    amountPaid = requiredAmount;
                }
                else
                {
                    // InvalidCurrency is reported as INSUFFICIENT_PAYMENT: nothing was paid in
                    // the gold currency, and existing clients already know this status.
                    outcome = PurchaseStatus.INSUFFICIENT_PAYMENT;
                    reason =
                        $"{payment}: paid {transfer.Amount} in {transfer.Amount.Currency}, required {requiredAmount} in {goldCurrency}";
                }
            }
            else
            {
                outcome = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                reason = NoRemainingReason(purchaseLog);
            }

            // A purchase granted by a version without the used-tx table, e.g. one still
            // running after the migration, has no used-tx record but a SUCCESS log.
            if (
                await _ticketRepo.FindSuccessfulPurchaseWithTx(
                    purchaseLog.TxId,
                    TicketPurchaseType.BATTLE,
                    purchaseLog.Id
                ) is { } legacyGrant
            )
            {
                await transaction.RollbackAsync();
                return await RejectAsDuplicateAsync(purchaseLog, legacyGrant);
            }

            // The tx id is the primary key of the used-tx table, so only one purchase can
            // settle a tx, across battle and refresh tickets and concurrent or repeated jobs.
            if (
                !await _ticketRepo.TryUseTicketPurchaseTx(
                    purchaseLog.TxId,
                    TicketPurchaseType.BATTLE,
                    purchaseLog.Id,
                    purchaseLog.AvatarAddress,
                    outcome
                )
            )
            {
                await transaction.RollbackAsync();
                return await RejectAsDuplicateAsync(purchaseLog);
            }

            if (outcome == PurchaseStatus.SUCCESS)
            {
                await transaction.CreateSavepointAsync(grantSavepoint);
                if (!await UpdateTicket(season, purchaseLog))
                {
                    // Another purchase used up the limit since the check above.
                    await transaction.RollbackToSavepointAsync(grantSavepoint);
                    outcome = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                    reason = NoRemainingReason(purchaseLog);
                    amountPaid = null;
                    await _ticketRepo.SetUsedTicketPurchaseTxOutcome(purchaseLog.TxId, outcome);
                }
            }

            if (
                !await UpdateInProgressAsync(
                    purchaseLog,
                    outcome,
                    exceptionNames: reason,
                    amountPaid: amountPaid
                )
            )
            {
                // The log already has a final status, so nothing is settled.
                await transaction.RollbackAsync();
                return "Already processed";
            }

            await transaction.CommitAsync();
        }

        return reason ?? "success";
    }

    private async Task<string> RejectAsDuplicateAsync(
        BattleTicketPurchaseLog purchaseLog,
        UsedTicketPurchaseTx? usedBy = null
    )
    {
        var usedTx = usedBy ?? await _ticketRepo.GetUsedTicketPurchaseTx(purchaseLog.TxId);
        if (usedTx is not null && IsUsedBy(usedTx, purchaseLog))
        {
            // Another run of this same job settled the purchase first.
            return "Already processed";
        }

        var reason = DescribeUsedTx(usedTx);
        await UpdateInProgressAsync(
            purchaseLog,
            PurchaseStatus.DUPLICATE_TRANSACTION,
            exceptionNames: reason
        );
        return reason;
    }

    /// <summary>
    /// Updates the log only while it is PENDING or TRACKING, so a late or repeated run of
    /// this job cannot overwrite a final status, and keeps the loaded log in step.
    /// </summary>
    private async Task<bool> UpdateInProgressAsync(
        BattleTicketPurchaseLog purchaseLog,
        PurchaseStatus? purchaseStatus = null,
        Shared.Models.Enums.TxStatus? txStatus = null,
        string? exceptionNames = null,
        decimal? amountPaid = null
    )
    {
        if (
            !await _ticketRepo.TryUpdateInProgressBattleTicketPurchaseLog(
                purchaseLog.Id,
                purchaseStatus,
                txStatus,
                exceptionNames,
                amountPaid
            )
        )
        {
            return false;
        }

        purchaseLog.PurchaseStatus = purchaseStatus ?? purchaseLog.PurchaseStatus;
        purchaseLog.TxStatus = txStatus ?? purchaseLog.TxStatus;
        purchaseLog.ExceptionNames = exceptionNames ?? purchaseLog.ExceptionNames;
        purchaseLog.AmountPaid = amountPaid ?? purchaseLog.AmountPaid;
        // The row is already written; the tracked copy must not be saved again.
        _dbContext.Entry(purchaseLog).State = EntityState.Unchanged;
        return true;
    }

    private static string NoRemainingReason(BattleTicketPurchaseLog purchaseLog) =>
        $"NoRemainingPurchaseCount: {purchaseLog.PurchaseCount} more tickets exceed the purchase limit";
}
