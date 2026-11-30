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

        var battleTicketStatusPerSeason = await _ticketRepo.GetBattleTicketStatusPerSeason(
            purchaseLog.SeasonId,
            purchaseLog.AvatarAddress
        );
        var battleTicketStatusPerRound = await _ticketRepo.GetBattleTicketStatusPerRound(
            purchaseLog.RoundId,
            purchaseLog.AvatarAddress
        );

        if (battleTicketStatusPerRound is not null)
        {
            if (
                battleTicketStatusPerRound.PurchaseCount + purchaseLog.PurchaseCount
                > season.BattleTicketPolicy.MaxPurchasableTicketsPerRound
            )
            {
                await _ticketRepo.UpdateBattleTicketPurchaseLog(
                    purchaseLog,
                    btpl =>
                    {
                        btpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                    }
                );
                return "NO_REMAINING_PURCHASE_COUNT";
            }
        }
        else if (purchaseLog.PurchaseCount > season.BattleTicketPolicy.MaxPurchasableTicketsPerRound)
        {
            await _ticketRepo.UpdateBattleTicketPurchaseLog(
                purchaseLog,
                btpl =>
                {
                    btpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                }
            );
            return "NO_REMAINING_PURCHASE_COUNT";
        }

        if (battleTicketStatusPerSeason is not null)
        {
            if (
                battleTicketStatusPerSeason.PurchaseCount + purchaseLog.PurchaseCount
                > season.BattleTicketPolicy.MaxPurchasableTicketsPerSeason
            )
            {
                await _ticketRepo.UpdateBattleTicketPurchaseLog(
                    purchaseLog,
                    btpl =>
                    {
                        btpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                    }
                );
                return "MAX_SEASON_TICKETS_REACHED";
            }
        }
        else if (purchaseLog.PurchaseCount > season.BattleTicketPolicy.MaxPurchasableTicketsPerSeason)
        {
            await _ticketRepo.UpdateBattleTicketPurchaseLog(
                purchaseLog,
                btpl =>
                {
                    btpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                }
            );
            return "MAX_SEASON_TICKETS_REACHED";
        }

        // Whether the tx was already used is checked only after the payment has been
        // validated, and settled when tickets are granted (see ProcessTicketPurchaseAsync).
        // Other claims of the same tx, in flight or rejected, therefore never block this
        // one, and a claim by anyone but the payer ends as INVALID_SENDER, not a duplicate.
        await _ticketRepo.UpdateBattleTicketPurchaseLog(
            purchaseLog,
            btpl =>
            {
                btpl.PurchaseStatus = PurchaseStatus.TRACKING;
            }
        );

        await _txTrackingService.TrackTransactionAsync(
            purchaseLog.TxId,
            async status =>
            {
                await _ticketRepo.UpdateBattleTicketPurchaseLog(
                    purchaseLog,
                    btpl =>
                    {
                        btpl.TxStatus = status.ToModelTxStatus();
                    }
                );
            },
            async successResponse =>
            {
                var (taActionValue, txSigner) = await FetchAndSearchTransferAssetAction(
                    purchaseLog.TxId
                );

                if (taActionValue is null)
                {
                    await _ticketRepo.UpdateBattleTicketPurchaseLog(
                        purchaseLog,
                        btpl =>
                        {
                            btpl.PurchaseStatus = PurchaseStatus.NOT_FOUND_TRANSFER_ASSETS_ACTION;
                        }
                    );
                    processResult = $"Not found tx for {purchaseLog.TxId}";
                    return;
                }

                var requiredAmount = await CalcRequiredAmount(
                    season,
                    purchaseLog.AvatarAddress,
                    purchaseLog.PurchaseCount
                );
                var goldCurrency = await _goldCurrencyProvider.GetGoldCurrencyAsync();
                var validation = TicketPaymentValidator.Validate(
                    taActionValue,
                    txSigner,
                    purchaseLog.AvatarAddress,
                    _recipientAddress,
                    goldCurrency,
                    requiredAmount
                );

                // A tx that already bought tickets is a duplicate whatever it would pay for
                // now, as the price may have gone up since. Only a claim by the payer gets
                // here: anyone else's claim is INVALID_SENDER, never a duplicate.
                if (
                    validation != TicketPaymentValidationResult.InvalidSender
                    && await _ticketRepo.GetUsedTicketPurchaseTx(purchaseLog.TxId) is { } usedTx
                )
                {
                    if (IsUsedBy(usedTx, purchaseLog))
                    {
                        processResult = "Already granted";
                        return;
                    }

                    await _ticketRepo.UpdateBattleTicketPurchaseLog(
                        purchaseLog,
                        btpl =>
                        {
                            btpl.PurchaseStatus = PurchaseStatus.DUPLICATE_TRANSACTION;
                        }
                    );
                    processResult = $"{purchaseLog.TxId} is used tx";
                    return;
                }

                switch (validation)
                {
                    case TicketPaymentValidationResult.Valid:
                        processResult = await ProcessTicketPurchaseAsync(
                            season,
                            purchaseLog,
                            requiredAmount
                        );
                        return;
                    case TicketPaymentValidationResult.InvalidRecipient:
                        await _ticketRepo.UpdateBattleTicketPurchaseLog(
                            purchaseLog,
                            btpl =>
                            {
                                btpl.PurchaseStatus = PurchaseStatus.INVALID_RECIPIENT;
                            }
                        );
                        processResult = $"{taActionValue.Recipient} is not ops address";
                        return;
                    case TicketPaymentValidationResult.InvalidSender:
                        await _ticketRepo.UpdateBattleTicketPurchaseLog(
                            purchaseLog,
                            btpl =>
                            {
                                btpl.PurchaseStatus = PurchaseStatus.INVALID_SENDER;
                            }
                        );
                        processResult =
                            $"Tx signer {txSigner} (sender {taActionValue.Sender}) does not own avatar {purchaseLog.AvatarAddress}";
                        return;
                    case TicketPaymentValidationResult.InvalidCurrency:
                    case TicketPaymentValidationResult.InsufficientPayment:
                    default:
                        // InvalidCurrency is reported as INSUFFICIENT_PAYMENT: nothing was paid
                        // in the gold currency, and existing clients already know this status.
                        await _ticketRepo.UpdateBattleTicketPurchaseLog(
                            purchaseLog,
                            btpl =>
                            {
                                btpl.PurchaseStatus = PurchaseStatus.INSUFFICIENT_PAYMENT;
                            }
                        );
                        processResult =
                            $"Insufficient payment ({validation}). paid: {taActionValue.Amount} required: {requiredAmount} {goldCurrency}";
                        return;
                }
            },
            async failureResponse =>
            {
                await _ticketRepo.UpdateBattleTicketPurchaseLog(
                    purchaseLog,
                    btpl =>
                    {
                        btpl.TxStatus = Shared.Models.Enums.TxStatus.FAILURE;
                        btpl.PurchaseStatus = PurchaseStatus.TX_FAILED;
                        btpl.ExceptionNames = failureResponse.ExceptionNames is not null
                            ? string.Join(", ", failureResponse.ExceptionNames)
                            : null;
                    }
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

    private async Task<string> ProcessTicketPurchaseAsync(
        Season season,
        BattleTicketPurchaseLog purchaseLog,
        decimal requiredAmount
    )
    {
        bool txAlreadyUsed;
        await using (
            var transaction = await _dbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted
            )
        )
        {
            // Record the tx as used before granting anything. Its primary key lets only one
            // purchase redeem a tx, across battle and refresh tickets and across concurrent
            // or repeated jobs.
            txAlreadyUsed = !await _ticketRepo.TryUseTicketPurchaseTx(
                purchaseLog.TxId,
                TicketPurchaseType.BATTLE,
                purchaseLog.Id,
                purchaseLog.AvatarAddress
            );

            if (!txAlreadyUsed && await UpdateTicket(season, purchaseLog))
            {
                await _ticketRepo.UpdateBattleTicketPurchaseLog(
                    purchaseLog,
                    btpl =>
                    {
                        btpl.PurchaseStatus = PurchaseStatus.SUCCESS;
                        btpl.AmountPaid = requiredAmount;
                    }
                );
                await transaction.CommitAsync();
                return "success";
            }

            await transaction.RollbackAsync();
        }

        // The final status is written after the rollback so that it is kept.
        if (txAlreadyUsed)
        {
            var usedTx = await _ticketRepo.GetUsedTicketPurchaseTx(purchaseLog.TxId);
            if (usedTx is not null && IsUsedBy(usedTx, purchaseLog))
            {
                // Another run of this same job granted the tickets first.
                return "Already granted";
            }

            await _ticketRepo.UpdateBattleTicketPurchaseLog(
                purchaseLog,
                btpl =>
                {
                    btpl.PurchaseStatus = PurchaseStatus.DUPLICATE_TRANSACTION;
                }
            );
            return $"{purchaseLog.TxId} is used tx";
        }

        await _ticketRepo.UpdateBattleTicketPurchaseLog(
            purchaseLog,
            btpl =>
            {
                btpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
            }
        );
        return "NO_REMAINING_PURCHASE_COUNT";
    }
}
