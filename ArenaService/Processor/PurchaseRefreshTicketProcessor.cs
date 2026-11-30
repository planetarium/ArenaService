using System.Globalization;
using System.Text.RegularExpressions;
using ArenaService.ActionValues;
using ArenaService.Client;
using ArenaService.Shared.Extensions;
using ArenaService.Options;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Models.RefreshTicket;
using ArenaService.Utils;
using Bencodex;
using Bencodex.Types;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ArenaService.Extensions;
using ArenaService.Services;
using ArenaService.Shared.Data;
using System.Data;

namespace ArenaService.Worker;

public class PurchaseRefreshTicketProcessor
{
    private readonly Address _recipientAddress;
    private readonly Codec Codec = new();
    private readonly ILogger<PurchaseRefreshTicketProcessor> _logger;
    private readonly IHeadlessClient _client;
    private readonly ITicketRepository _ticketRepo;
    private readonly ISeasonRepository _seasonRepo;
    private readonly ITxTrackingService _txTrackingService;
    private readonly IGoldCurrencyProvider _goldCurrencyProvider;
    private readonly ArenaDbContext _dbContext;

    public PurchaseRefreshTicketProcessor(
        ILogger<PurchaseRefreshTicketProcessor> logger,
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

        var purchaseLog = await _ticketRepo.GetRefreshTicketPurchaseLogById(purchaseLogId);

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
            q => q.Include(s => s.RefreshTicketPolicy)
        );

        // Initial validation for purchase limits
        var refreshTicketStatusPerRound = await _ticketRepo.GetRefreshTicketStatusPerRound(
            purchaseLog.RoundId,
            purchaseLog.AvatarAddress
        );

        if (refreshTicketStatusPerRound is not null)
        {
            if (
                refreshTicketStatusPerRound.PurchaseCount + purchaseLog.PurchaseCount
                > season.RefreshTicketPolicy.MaxPurchasableTicketsPerRound
            )
            {
                await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                    purchaseLog,
                    rtpl =>
                    {
                        rtpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                    }
                );
                return "NO_REMAINING_PURCHASE_COUNT";
            }
        }
        else if (purchaseLog.PurchaseCount > season.RefreshTicketPolicy.MaxPurchasableTicketsPerRound)
        {
            await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                purchaseLog,
                rtpl =>
                {
                    rtpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
                }
            );
            return "NO_REMAINING_PURCHASE_COUNT";
        }

        // Whether the tx was already used is checked only after the payment has been
        // validated, and settled when tickets are granted (see ProcessTicketPurchaseAsync).
        // Other claims of the same tx, in flight or rejected, therefore never block this
        // one, and a claim by anyone but the payer ends as INVALID_SENDER, not a duplicate.
        await _ticketRepo.UpdateRefreshTicketPurchaseLog(
            purchaseLog,
            rtpl =>
            {
                rtpl.PurchaseStatus = PurchaseStatus.TRACKING;
            }
        );

        await _txTrackingService.TrackTransactionAsync(
            purchaseLog.TxId,
            async status =>
            {
                await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                    purchaseLog,
                    rtpl =>
                    {
                        rtpl.TxStatus = status.ToModelTxStatus();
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
                    await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                        purchaseLog,
                        rtpl =>
                        {
                            rtpl.PurchaseStatus = PurchaseStatus.NOT_FOUND_TRANSFER_ASSETS_ACTION;
                        }
                    );
                    processResult = $"Not found tx for {purchaseLog.TxId}";
                    return;
                }

                var requiredAmount = await CalcRequiredAmount(
                    season,
                    purchaseLog.RoundId,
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

                    await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                        purchaseLog,
                        rtpl =>
                        {
                            rtpl.PurchaseStatus = PurchaseStatus.DUPLICATE_TRANSACTION;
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
                        await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                            purchaseLog,
                            rtpl =>
                            {
                                rtpl.PurchaseStatus = PurchaseStatus.INVALID_RECIPIENT;
                            }
                        );
                        processResult = $"{taActionValue.Recipient} is not ops address";
                        return;
                    case TicketPaymentValidationResult.InvalidSender:
                        await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                            purchaseLog,
                            rtpl =>
                            {
                                rtpl.PurchaseStatus = PurchaseStatus.INVALID_SENDER;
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
                        await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                            purchaseLog,
                            rtpl =>
                            {
                                rtpl.PurchaseStatus = PurchaseStatus.INSUFFICIENT_PAYMENT;
                            }
                        );
                        processResult =
                            $"Insufficient payment ({validation}). paid: {taActionValue.Amount} required: {requiredAmount} {goldCurrency}";
                        return;
                }
            },
            async failureResponse =>
            {
                await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                    purchaseLog,
                    rtpl =>
                    {
                        rtpl.TxStatus = Shared.Models.Enums.TxStatus.FAILURE;
                        rtpl.PurchaseStatus = PurchaseStatus.TX_FAILED;
                        rtpl.ExceptionNames = failureResponse.ExceptionNames is not null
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
        RefreshTicketPurchaseLog purchaseLog
    ) =>
        usedTx.TicketType == TicketPurchaseType.REFRESH && usedTx.PurchaseLogId == purchaseLog.Id;

    private async Task<decimal> CalcRequiredAmount(
        Season season,
        int roundId,
        Address avatarAddress,
        int purchaseCount
    )
    {
        var requiredAmount = 0m;

        var refreshTicketStatusPerRound = await _ticketRepo.GetRefreshTicketStatusPerRound(
            roundId,
            avatarAddress
        );
        var purchasedCount = refreshTicketStatusPerRound is null
            ? 0
            : refreshTicketStatusPerRound.PurchaseCount;

        for (int i = 0; i < purchaseCount; i++)
        {
            requiredAmount += season.RefreshTicketPolicy.GetPrice(purchasedCount + i);
        }

        return requiredAmount;
    }

    private async Task<bool> UpdateTicket(Season season, RefreshTicketPurchaseLog purchaseLog)
    {
        var existRefreshTicketStatusPerRound = await _ticketRepo.GetRefreshTicketStatusPerRound(
            purchaseLog.RoundId,
            purchaseLog.AvatarAddress
        );

        if (existRefreshTicketStatusPerRound is null)
        {
            await _ticketRepo.AddRefreshTicketStatusPerRound(
                purchaseLog.SeasonId,
                purchaseLog.RoundId,
                purchaseLog.AvatarAddress,
                season.RefreshTicketPolicyId,
                season.RefreshTicketPolicy.DefaultTicketsPerRound + purchaseLog.PurchaseCount,
                0,
                purchaseLog.PurchaseCount
            );
        }
        else
        {
            var updated = await _ticketRepo.TryUpdateRefreshTicketStatusPerRound(
                purchaseLog.RoundId,
                purchaseLog.AvatarAddress,
                purchaseLog.PurchaseCount,
                season.RefreshTicketPolicy.MaxPurchasableTicketsPerRound
            );

            if (!updated)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<string> ProcessTicketPurchaseAsync(
        Season season,
        RefreshTicketPurchaseLog purchaseLog,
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
                TicketPurchaseType.REFRESH,
                purchaseLog.Id,
                purchaseLog.AvatarAddress
            );

            if (!txAlreadyUsed && await UpdateTicket(season, purchaseLog))
            {
                await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                    purchaseLog,
                    rtpl =>
                    {
                        rtpl.PurchaseStatus = PurchaseStatus.SUCCESS;
                        rtpl.AmountPaid = requiredAmount;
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

            await _ticketRepo.UpdateRefreshTicketPurchaseLog(
                purchaseLog,
                rtpl =>
                {
                    rtpl.PurchaseStatus = PurchaseStatus.DUPLICATE_TRANSACTION;
                }
            );
            return $"{purchaseLog.TxId} is used tx";
        }

        await _ticketRepo.UpdateRefreshTicketPurchaseLog(
            purchaseLog,
            rtpl =>
            {
                rtpl.PurchaseStatus = PurchaseStatus.NO_REMAINING_PURCHASE_COUNT;
            }
        );
        return "MAX_TICKETS_REACHED";
    }
}
