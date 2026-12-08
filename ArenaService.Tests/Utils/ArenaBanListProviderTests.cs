using ArenaService.Shared.Extensions;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ArenaService.Tests.Utils;

public class ArenaBanListProviderTests
{
    private static readonly Address ConfigAgent = new PrivateKey().Address;
    private static readonly Address ConfigAvatar = new PrivateKey().Address;

    private readonly FakeArenaBanRepository _repository = new();

    private ArenaBanListProvider CreateProvider(ArenaBanList? configured = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IArenaBanRepository>(_repository);
        return new ArenaBanListProvider(
            configured ?? new ArenaBanList([ConfigAgent], [ConfigAvatar]),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ArenaBanListProvider>.Instance
        );
    }

    private static Address AvatarOf(Address agent, int slot) =>
        agent.Derive($"avatar-state-{slot}");

    [Fact]
    public void BeforeTheFirstRefresh_OnlyTheConfiguredBansApply()
    {
        _repository.Set([new PrivateKey().Address], []);
        var provider = CreateProvider();

        Assert.Same(provider.Configured, provider.Current);
        Assert.Null(provider.Snapshot.RefreshedAt);
        Assert.Empty(provider.Snapshot.DatabaseBans);
    }

    [Fact]
    public async Task Refresh_UnitesTheConfiguredAndTheDatabaseBans()
    {
        var dbAgent = new PrivateKey().Address;
        var dbAvatar = new PrivateKey().Address;
        _repository.Set([dbAgent, ConfigAgent], [dbAvatar]);
        var provider = CreateProvider();

        Assert.True(await provider.RefreshAsync());

        var banList = provider.Current;
        Assert.Equal([ConfigAgent, dbAgent], banList.AgentAddresses);
        Assert.Equal([ConfigAvatar, dbAvatar], banList.AvatarAddresses);
        Assert.True(banList.IsAgentBanned(dbAgent));
        Assert.True(banList.IsAgentBanned(ConfigAgent));
        Assert.True(banList.IsAvatarBanned(dbAvatar));
        Assert.True(banList.IsAvatarBanned(ConfigAvatar));
        Assert.NotNull(provider.Snapshot.RefreshedAt);
        Assert.Equal(3, provider.Snapshot.DatabaseBans.Count);
    }

    [Fact]
    public async Task AnAgentBannedInTheDatabase_HasItsAvatarSlotsBanned()
    {
        var dbAgent = new PrivateKey().Address;
        _repository.Set([dbAgent], []);
        var provider = CreateProvider(ArenaBanList.Empty);

        await provider.RefreshAsync();

        for (var slot = 0; slot < 3; slot++)
        {
            Assert.True(provider.Current.IsAvatarBanned(AvatarOf(dbAgent, slot)));
        }

        Assert.False(provider.Current.IsAvatarBanned(AvatarOf(dbAgent, 3)));
        Assert.Equal(
            3,
            provider.Current.BannedAvatarAddresses.Count
        );
        Assert.Equal(
            $"avatar {AvatarOf(dbAgent, 1)}",
            provider.Current.FindBanned([new PrivateKey().Address], [AvatarOf(dbAgent, 1)])
        );
    }

    [Fact]
    public async Task Refresh_PicksUpNewAndLiftedBans()
    {
        var first = new PrivateKey().Address;
        var second = new PrivateKey().Address;
        var provider = CreateProvider();
        _repository.Set([first], []);
        await provider.RefreshAsync();
        var before = provider.Current;

        _repository.Set([second], []);
        await provider.RefreshAsync();

        Assert.False(provider.Current.IsAgentBanned(first));
        Assert.True(provider.Current.IsAgentBanned(second));
        // The configured bans cannot be lifted through the database.
        Assert.True(provider.Current.IsAgentBanned(ConfigAgent));
        Assert.True(provider.Current.IsAvatarBanned(ConfigAvatar));
        // Snapshots are immutable: one handed out earlier does not change.
        Assert.True(before.IsAgentBanned(first));
        Assert.False(before.IsAgentBanned(second));
    }

    [Fact]
    public async Task AFailedRefresh_KeepsTheLastSnapshot()
    {
        var dbAgent = new PrivateKey().Address;
        _repository.Set([dbAgent], []);
        var provider = CreateProvider();
        await provider.RefreshAsync();
        var snapshot = provider.Snapshot;

        _repository.Failure = new InvalidOperationException("database is down");
        Assert.False(await provider.RefreshAsync());

        Assert.Same(snapshot, provider.Snapshot);
        Assert.True(provider.Current.IsAgentBanned(dbAgent));

        _repository.Failure = null;
        _repository.Set([], []);
        Assert.True(await provider.RefreshAsync());
        Assert.False(provider.Current.IsAgentBanned(dbAgent));
    }

    [Fact]
    public async Task AFailedFirstRefresh_KeepsTheConfiguredBans()
    {
        _repository.Failure = new InvalidOperationException("database is down");
        var provider = CreateProvider();

        Assert.False(await provider.RefreshAsync());

        Assert.True(provider.Current.IsAgentBanned(ConfigAgent));
        Assert.Null(provider.Snapshot.RefreshedAt);
    }

    [Fact]
    public async Task ListingAnAvatarOfABannedAgent_ChangesTheList()
    {
        var agent = new PrivateKey().Address;
        var slot = AvatarOf(agent, 0);
        var provider = CreateProvider(ArenaBanList.Empty);
        _repository.Set([agent], []);
        await provider.RefreshAsync();

        // The avatar is banned either way, but it is now listed by itself.
        _repository.Set([agent], [slot]);
        await provider.RefreshAsync();

        Assert.Equal([slot], provider.Current.AvatarAddresses);
        Assert.True(provider.Current.IsAvatarListed(slot));
    }

    [Fact]
    public async Task AnUnchangedRefresh_KeepsTheSameBanList()
    {
        _repository.Set([new PrivateKey().Address], []);
        var provider = CreateProvider();
        await provider.RefreshAsync();
        var banList = provider.Current;

        await provider.RefreshAsync();

        Assert.Same(banList, provider.Current);
    }

    [Fact]
    public async Task TheRegisteredSource_IsTheLiveProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddArenaBanList(configuration);
        services.AddSingleton<IArenaBanRepository>(_repository);
        using var root = services.BuildServiceProvider(validateScopes: true);
        var agent = new PrivateKey().Address;

        // A consumer created before the ban, like a back office page that stays open, still
        // sees it once the list is refreshed.
        using var scope = root.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<IArenaBanListSource>();
        Assert.False(source.Current.IsAgentBanned(agent));

        _repository.Set([agent], []);
        await root.GetRequiredService<ArenaBanListProvider>().RefreshAsync();

        Assert.Same(root.GetRequiredService<ArenaBanListProvider>(), source);
        Assert.True(source.Current.IsAgentBanned(agent));
    }

    [Fact]
    public void AFixedBanList_IsItsOwnSource()
    {
        var banList = new ArenaBanList([ConfigAgent], []);

        Assert.Same(banList, ((IArenaBanListSource)banList).Current);
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData("", 60)]
    [InlineData("5", 5)]
    [InlineData("300", 300)]
    public void RefreshInterval_ComesFromTheSettings(string? value, int seconds)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["ArenaBan:RefreshSeconds"] = value }
            )
            .Build();

        Assert.Equal(
            TimeSpan.FromSeconds(seconds),
            ArenaBanListRefresher.IntervalFromConfiguration(configuration)
        );
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("soon")]
    public void AnInvalidRefreshInterval_StopsStartup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["ArenaBan:RefreshSeconds"] = value }
            )
            .Build();

        Assert.Throws<FormatException>(
            () => ArenaBanListRefresher.IntervalFromConfiguration(configuration)
        );
    }

    [Fact]
    public async Task Refresher_ReadsTheDatabaseBeforeStartingAndThenPeriodically()
    {
        var first = new PrivateKey().Address;
        var second = new PrivateKey().Address;
        _repository.Set([first], []);
        var provider = CreateProvider();
        var observer = new RecordingObserver();
        var refresher = new ArenaBanListRefresher(
            provider,
            [new ThrowingObserver(), observer],
            NullLogger<ArenaBanListRefresher>.Instance,
            TimeSpan.FromMilliseconds(50)
        );

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            // StartAsync returns only after the first read.
            Assert.True(provider.Current.IsAgentBanned(first));

            _repository.Set([second], []);
            await WaitUntilAsync(() =>
                observer.Seen.Any(b => b.IsAgentBanned(second) && !b.IsAgentBanned(first))
            );

            // A failing refresh keeps the list and the refresher keeps going.
            _repository.Failure = new InvalidOperationException("database is down");
            var reads = _repository.Reads;
            await WaitUntilAsync(() => _repository.Reads >= reads + 2);
            Assert.True(provider.Current.IsAgentBanned(second));
            Assert.True(observer.Seen.Last().IsAgentBanned(second));
        }
        finally
        {
            await refresher.StopAsync(CancellationToken.None);
        }

        // The first observer throws every time; the next one is still told.
        Assert.True(observer.Seen.First().IsAgentBanned(first));
    }

    [Fact]
    public async Task Refresher_StartsWithTheConfiguredBans_WhenTheDatabaseDoesNotAnswer()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IArenaBanRepository>(new HangingArenaBanRepository());
        var provider = new ArenaBanListProvider(
            new ArenaBanList([ConfigAgent], []),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ArenaBanListProvider>.Instance
        );
        var refresher = new ArenaBanListRefresher(
            provider,
            [],
            NullLogger<ArenaBanListRefresher>.Instance,
            TimeSpan.FromHours(1),
            startupTimeout: TimeSpan.FromMilliseconds(100)
        );

        // The repository fails with something other than a cancellation once the startup
        // timeout has passed; the host must start all the same.
        await refresher.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await refresher.StopAsync(CancellationToken.None);

        Assert.True(provider.Current.IsAgentBanned(ConfigAgent));
        Assert.Null(provider.Snapshot.RefreshedAt);
    }

    private sealed class HangingArenaBanRepository : IArenaBanRepository
    {
        public async Task<List<ArenaService.Shared.Models.ArenaBan>> GetActiveBansAsync(
            CancellationToken cancellationToken = default
        )
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("connection timed out");
            }

            return [];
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out");
            await Task.Delay(20);
        }
    }

    private sealed class RecordingObserver : IArenaBanListObserver
    {
        private readonly List<ArenaBanList> _seen = new();

        public IReadOnlyList<ArenaBanList> Seen
        {
            get
            {
                lock (_seen)
                {
                    return _seen.ToList();
                }
            }
        }

        public Task OnBanListRefreshedAsync(ArenaBanList banList, CancellationToken cancellationToken)
        {
            lock (_seen)
            {
                _seen.Add(banList);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingObserver : IArenaBanListObserver
    {
        public Task OnBanListRefreshedAsync(
            ArenaBanList banList,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("observer failed");
    }
}
