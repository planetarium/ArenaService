using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;

namespace ArenaService.Worker;

/// <summary>
/// Removes the banned avatars (<see cref="ArenaBanList"/>) from the rankings already in Redis
/// when the service starts, so a ban added with a restart takes effect on the current round's
/// ranks at once. Rankings built or updated afterwards leave banned avatars out by themselves
/// (<see cref="RankingRepository"/>).
/// </summary>
public class ArenaBanRankingPurgeWorker : BackgroundService
{
    private const int MaxAttempts = 5;

    private readonly ILogger<ArenaBanRankingPurgeWorker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly ArenaBanList _banList;

    public ArenaBanRankingPurgeWorker(
        ILogger<ArenaBanRankingPurgeWorker> logger,
        IServiceProvider serviceProvider,
        ArenaBanList banList
    )
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _banList = banList;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_banList.IsEmpty)
        {
            return;
        }

        _logger.LogInformation(
            "Arena ban list: {AgentCount} agents, {AvatarCount} avatars",
            _banList.AgentAddresses.Count,
            _banList.AvatarAddresses.Count
        );

        for (var attempt = 1; attempt <= MaxAttempts && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var rankingRepo = scope.ServiceProvider.GetRequiredService<IRankingRepository>();
                var removed = await rankingRepo.RemoveBannedAvatarsAsync();
                _logger.LogInformation(
                    "Removed {Count} banned avatar entries from the rankings",
                    removed
                );
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "Failed to remove banned avatars from the rankings (attempt {Attempt})",
                    attempt
                );
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }
}
