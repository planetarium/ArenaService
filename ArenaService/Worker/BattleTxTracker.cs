using ArenaService.Client;
using ArenaService.Shared.Jwt;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using ArenaService.Utils;
using Bencodex;
using Hangfire;
using Libplanet.Crypto;
using Libplanet.Types.Tx;
using StackExchange.Redis;

namespace ArenaService.Worker;

public class BattleTxTracker : BackgroundService
{
    private readonly ILogger<BattleTxTracker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private const string ACTION_TYPE = "battle";
    private static readonly Codec Codec = new();

    public BattleTxTracker(ILogger<BattleTxTracker> logger, IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Starting BattleTxTracker...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using (var scope = _serviceProvider.CreateScope())
                {
                    var client = scope.ServiceProvider.GetRequiredService<IHeadlessClient>();
                    var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>();
                    var seasonCacheRepo =
                        scope.ServiceProvider.GetRequiredService<ISeasonCacheRepository>();
                    var jobClient =
                        scope.ServiceProvider.GetRequiredService<IBackgroundJobClient>();
                    var battleRepo = scope.ServiceProvider.GetRequiredService<IBattleRepository>();
                    var battleTokenValidator =
                        scope.ServiceProvider.GetRequiredService<BattleTokenValidator>();
                    var banList = scope
                        .ServiceProvider.GetRequiredService<IArenaBanListSource>()
                        .Current;

                    await ProcessTransactionsAsync(
                        client,
                        redis.GetDatabase(),
                        seasonCacheRepo,
                        battleRepo,
                        jobClient,
                        battleTokenValidator,
                        banList,
                        stoppingToken
                    );
                }
            }
            catch (TaskCanceledException ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "HTTP request timed out. Retrying...");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, $"An error occurred in Headless.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex, $"An error occurred in Redis.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in BattleTxTracker");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    private async Task ProcessTransactionsAsync(
        IHeadlessClient client,
        IDatabase redis,
        ISeasonCacheRepository seasonCacheRepo,
        IBattleRepository battleRepo,
        IBackgroundJobClient jobClient,
        BattleTokenValidator battleTokenValidator,
        ArenaBanList banList,
        CancellationToken stoppingToken
    )
    {
        var currentBlockIndex = await seasonCacheRepo.GetBlockIndexAsync();
        var lastProcessedBlock = await GetLastProcessedBlockAsync(redis);
        var startingBlock = lastProcessedBlock;

        if (startingBlock >= currentBlockIndex)
        {
            return;
        }

        if (startingBlock < currentBlockIndex - 50000)
        {
            await SetLastProcessedBlockAsync(redis, currentBlockIndex - 100);
            return;
        }

        var blockDiff = currentBlockIndex - startingBlock;

        _logger.LogInformation(
            $"Processing transactions from block {startingBlock} to {currentBlockIndex}"
        );

        int limit = 1;
        if (blockDiff > 50)
        {
            limit = 30;
        }
        else if (blockDiff >= 30)
        {
            limit = 10;
        }
        else if (blockDiff > 10)
        {
            limit = 5;
        }

        var response = await RetryUtility.RetryAsync(
            async () =>
            {
                var response = await client.GetTxs.ExecuteAsync(
                    startingBlock,
                    limit,
                    ACTION_TYPE,
                    [TxStatus.Success, TxStatus.Staging],
                    stoppingToken
                );
                if (response?.Data?.Transaction?.NcTransactions == null)
                {
                    _logger.LogInformation("Transaction response is null. Retrying...");
                    return null;
                }
                return response;
            },
            maxAttempts: 5,
            delayMilliseconds: 2000,
            successCondition: response => response?.Data?.Transaction?.NcTransactions != null,
            onRetry: attempt =>
            {
                _logger.LogDebug(
                    $"Retry attempt {attempt}: Transaction response is null, retrying..."
                );
            }
        );

        if (response?.Data?.Transaction?.NcTransactions == null)
        {
            return;
        }

        foreach (var tx in response.Data.Transaction.NcTransactions)
        {
            try
            {
                foreach (var action in tx!.Actions)
                {
                    var actionValue = Codec.Decode(Convert.FromHexString(action!.Raw));

                    if (
                        BattleActionParser.TryParseActionPayload(
                            actionValue,
                            out var battleActionValue
                        )
                    )
                    {
                        _logger.LogInformation($"Found battle action in transaction {tx.Id}");
                        var battleToken = battleActionValue.Memo;

                        if (
                            !battleTokenValidator.TryValidateBattleToken(
                                battleToken,
                                out var payload
                            )
                        )
                        {
                            continue;
                        }

                        var battleId = Convert.ToInt32(payload["bid"]);
                        var battle = await battleRepo.GetBattleAsync(battleId);
                        if (battle is null)
                        {
                            continue;
                        }

                        // The token only names the battle, and anyone can copy it from a staged
                        // tx. Link only a tx sent by the battle's own avatar, so a copied token
                        // cannot replace the tx of someone else's battle.
                        var owner = BattleActionValidator.ValidateOwner(
                            battleActionValue,
                            new Address(tx.Signer),
                            battle.AvatarAddress
                        );
                        if (owner != BattleActionValidationResult.Valid)
                        {
                            _logger.LogWarning(
                                "Ignoring tx {TxId} for battle {BattleId}: {Result} "
                                    + "(signer {Signer}, maa {MyAvatar}, battle avatar {BattleAvatar})",
                                tx.Id,
                                battleId,
                                owner,
                                tx.Signer,
                                battleActionValue.MyAvatarAddress,
                                battle.AvatarAddress
                            );
                            continue;
                        }

                        // A token issued before a ban can still be used: record the tx but do
                        // not process (score) the battle of a banned agent or avatar.
                        var banned = banList.FindBanned(
                            [new Address(tx.Signer)],
                            [battleActionValue.MyAvatarAddress, battleActionValue.EnemyAvatarAddress]
                        );
                        if (banned is not null)
                        {
                            _logger.LogWarning(
                                "Not processing tx {TxId} for battle {BattleId}: {Banned} is on the arena ban list",
                                tx.Id,
                                battleId,
                                banned
                            );
                            if (battle.BattleStatus == Shared.Models.Enums.BattleStatus.SUCCESS)
                            {
                                // Scored before the ban: leave the record as it is.
                                continue;
                            }

                            await battleRepo.UpdateBattle(
                                battleId,
                                b =>
                                {
                                    b.TxId = TxId.FromHex(tx.Id);
                                    b.BattleStatus = Shared.Models.Enums.BattleStatus.INVALID_BATTLE;
                                }
                            );
                            continue;
                        }

                        await battleRepo.UpdateBattle(
                            battleId,
                            b =>
                            {
                                b.TxId = TxId.FromHex(tx.Id);
                            }
                        );

                        jobClient.Enqueue<BattleProcessor>(x => x.ProcessAsync(battleId));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to process transaction {tx.Id}");
                throw;
            }
        }

        await SetLastProcessedBlockAsync(redis, startingBlock + limit);
    }

    private async Task<long> GetLastProcessedBlockAsync(IDatabase redis)
    {
        using var scope = _serviceProvider.CreateScope();
        var blockTrackerRepo = scope.ServiceProvider.GetRequiredService<IBlockTrackerRepository>();
        return await blockTrackerRepo.GetBattleTxTrackerBlockIndexAsync();
    }

    private async Task SetLastProcessedBlockAsync(IDatabase redis, long blockIndex)
    {
        using var scope = _serviceProvider.CreateScope();
        var blockTrackerRepo = scope.ServiceProvider.GetRequiredService<IBlockTrackerRepository>();
        await blockTrackerRepo.SetBattleTxTrackerBlockIndexAsync(blockIndex);
    }
}
