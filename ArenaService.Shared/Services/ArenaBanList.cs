using System.Globalization;
using ArenaService.Shared.Data;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ArenaService.Shared.Services;

/// <summary>
/// An immutable set of agents and avatars that operators have shut out of the arena.
/// <para>
/// The ban list in force is the union of the <c>ArenaBan</c> configuration section
/// (<see cref="FromConfiguration"/>: <c>ArenaBan__AgentAddresses</c> and
/// <c>ArenaBan__AvatarAddresses</c>, each a comma separated list or a configuration array,
/// <c>ArenaBan__AgentAddresses__0</c>, ...) and the bans in the database that the back office
/// API manages. <see cref="ArenaBanListProvider"/> holds it and refreshes it from the database
/// every <c>ArenaBan__RefreshSeconds</c>; consumers take an <see cref="IArenaBanListSource"/>
/// and read the list in force when they check.
/// </para>
/// <para>
/// An avatar is banned if it is listed or if it is one of the three avatar slots of a listed
/// agent, so banning an agent bans all of its avatars.
/// </para>
/// </summary>
public sealed class ArenaBanList : IArenaBanListSource
{
    public const string SectionName = "ArenaBan";
    public const string AgentAddressesKey = "AgentAddresses";
    public const string AvatarAddressesKey = "AvatarAddresses";
    public const string RefreshSecondsKey = "RefreshSeconds";

    private const int AvatarSlotCount = 3;
    private const string AvatarDeriveFormat = "avatar-state-{0}";

    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    public static readonly ArenaBanList Empty = new([], []);

    private readonly HashSet<Address> _agents;
    private readonly HashSet<Address> _listedAvatars;
    private readonly HashSet<Address> _avatars;

    public ArenaBanList(IEnumerable<Address> agentAddresses, IEnumerable<Address> avatarAddresses)
    {
        AgentAddresses = agentAddresses.Distinct().ToList();
        AvatarAddresses = avatarAddresses.Distinct().ToList();
        _agents = AgentAddresses.ToHashSet();
        _listedAvatars = AvatarAddresses.ToHashSet();
        _avatars = AvatarAddresses
            .Concat(AgentAddresses.SelectMany(AvatarsOf))
            .ToHashSet();
    }

    /// <summary>The banned agent addresses as listed.</summary>
    public IReadOnlyList<Address> AgentAddresses { get; }

    /// <summary>The banned avatar addresses as listed.</summary>
    public IReadOnlyList<Address> AvatarAddresses { get; }

    /// <summary>
    /// Every banned avatar: the listed ones and the avatar slots of the listed agents.
    /// </summary>
    public IReadOnlyCollection<Address> BannedAvatarAddresses => _avatars;

    public bool IsEmpty => _agents.Count == 0 && _avatars.Count == 0;

    /// <summary>A fixed ban list is its own source.</summary>
    ArenaBanList IArenaBanListSource.Current => this;

    public bool IsAgentBanned(Address agentAddress) => _agents.Contains(agentAddress);

    /// <summary>
    /// Whether this list lists and bans exactly the same agents and avatars as
    /// <paramref name="other"/>.
    /// </summary>
    public bool SetEquals(ArenaBanList other) =>
        _agents.SetEquals(other._agents)
        && _listedAvatars.SetEquals(other._listedAvatars)
        && _avatars.SetEquals(other._avatars);

    public bool IsAvatarBanned(Address avatarAddress) => _avatars.Contains(avatarAddress);

    /// <summary>
    /// Whether the avatar is listed by itself, not only as an avatar slot of a listed agent.
    /// </summary>
    public bool IsAvatarListed(Address avatarAddress) => _listedAvatars.Contains(avatarAddress);

    /// <summary>
    /// Returns a description of the first banned address among <paramref name="agents"/> and
    /// <paramref name="avatars"/> (e.g. <c>avatar 0x...</c>) for logs, or null if none is banned.
    /// </summary>
    public string? FindBanned(IEnumerable<Address?> agents, IEnumerable<Address?> avatars)
    {
        if (IsEmpty)
        {
            return null;
        }

        foreach (var agent in agents)
        {
            if (agent is { } a && IsAgentBanned(a))
            {
                return $"agent {a}";
            }
        }

        foreach (var avatar in avatars)
        {
            if (avatar is { } a && IsAvatarBanned(a))
            {
                return $"avatar {a}";
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the <c>ArenaBan</c> section. Throws <see cref="FormatException"/> on an entry that
    /// is not an address, so a mistyped ban stops the service instead of being skipped.
    /// </summary>
    public static ArenaBanList FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new ArenaBanList(
            ReadAddresses(section.GetSection(AgentAddressesKey)),
            ReadAddresses(section.GetSection(AvatarAddressesKey))
        );
    }

    /// <summary>
    /// Parses a 40 digit hexadecimal address, with or without <c>0x</c>, in any case.
    /// </summary>
    public static bool TryParseAddress(string? text, out Address address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var hex = text.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        if (hex.Length != Address.Size * 2 || !hex.All(Uri.IsHexDigit))
        {
            return false;
        }

        address = new Address(Convert.FromHexString(hex));
        return true;
    }

    private static List<Address> ReadAddresses(IConfigurationSection section)
    {
        var values = new List<string>();
        if (section.Value is { } value)
        {
            values.Add(value);
        }

        values.AddRange(
            section.GetChildren().Select(child => child.Value).OfType<string>()
        );

        var addresses = new List<Address>();
        foreach (
            var entry in values.SelectMany(v =>
                v.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            )
        )
        {
            if (!TryParseAddress(entry, out var address))
            {
                throw new FormatException(
                    $"{section.Path} has an entry that is not an address: '{entry}'."
                );
            }

            addresses.Add(address);
        }

        return addresses;
    }

    private static IEnumerable<Address> AvatarsOf(Address agentAddress) =>
        Enumerable
            .Range(0, AvatarSlotCount)
            .Select(index =>
                agentAddress.Derive(
                    string.Format(CultureInfo.InvariantCulture, AvatarDeriveFormat, index)
                )
            );
}

/// <summary>
/// Gives the ban list to check against. Consumers read <see cref="Current"/> when they use it
/// rather than keeping it, so that a long-lived consumer (a back office page, a worker) sees
/// bans added later. <see cref="ArenaBanListProvider"/> is the live source; an
/// <see cref="ArenaBanList"/> is a fixed one.
/// </summary>
public interface IArenaBanListSource
{
    ArenaBanList Current { get; }
}

/// <summary>
/// The ban list in force (<see cref="BanList"/>), with the database bans it was built from.
/// </summary>
/// <param name="BanList">The configured bans and the active database bans together.</param>
/// <param name="DatabaseBans">The active bans read from the database.</param>
/// <param name="RefreshedAt">When the database was last read successfully, or null if never.</param>
public sealed record ArenaBanListSnapshot(
    ArenaBanList BanList,
    IReadOnlyList<ArenaBan> DatabaseBans,
    DateTimeOffset? RefreshedAt
);

/// <summary>
/// Holds the ban list in force: the bans in the <c>ArenaBan</c> settings together with the
/// active bans in the database (<see cref="IArenaBanRepository"/>), as an immutable snapshot
/// that <see cref="RefreshAsync"/> replaces. Checks against it never touch the database.
/// <para>
/// Until the database has been read the snapshot holds the configured bans only. A refresh
/// that fails keeps the last snapshot.
/// </para>
/// </summary>
public sealed class ArenaBanListProvider : IArenaBanListSource
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ArenaBanListProvider> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private ArenaBanListSnapshot _snapshot;
    private int _consecutiveFailures;

    public ArenaBanListProvider(
        ArenaBanList configured,
        IServiceScopeFactory scopeFactory,
        ILogger<ArenaBanListProvider> logger
    )
    {
        Configured = configured;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _snapshot = new ArenaBanListSnapshot(configured, [], null);
    }

    /// <summary>The bans in the <c>ArenaBan</c> settings, which the API cannot lift.</summary>
    public ArenaBanList Configured { get; }

    public ArenaBanListSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>The ban list in force.</summary>
    public ArenaBanList Current => Snapshot.BanList;

    /// <summary>
    /// Reads the active bans from the database and replaces the snapshot. Returns false, and
    /// keeps the last snapshot, if the database could not be read.
    /// </summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            List<ArenaBan> bans;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                bans = await scope
                    .ServiceProvider.GetRequiredService<IArenaBanRepository>()
                    .GetActiveBansAsync(cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Errors for the first failure and every tenth after it, so that a database
                // that stays unreachable does not raise an error every refresh.
                _consecutiveFailures++;
                _logger.Log(
                    _consecutiveFailures % 10 == 1 ? LogLevel.Error : LogLevel.Warning,
                    ex,
                    "Failed to read the arena ban list from the database ({Failures} in a row); "
                        + "keeping the last one",
                    _consecutiveFailures
                );
                return false;
            }

            _consecutiveFailures = 0;

            var previous = Snapshot;
            var banList = new ArenaBanList(
                Configured.AgentAddresses.Concat(AddressesOf(bans, ArenaBanKind.AGENT)),
                Configured.AvatarAddresses.Concat(AddressesOf(bans, ArenaBanKind.AVATAR))
            );
            var changed = !banList.SetEquals(previous.BanList);
            if (!changed)
            {
                // Keep the instance so that unchanged refreshes do not churn snapshots.
                banList = previous.BanList;
            }

            if (changed || previous.RefreshedAt is null)
            {
                _logger.LogInformation(
                    "Arena ban list: {AgentCount} agents and {AvatarCount} avatars "
                        + "({ConfiguredAgentCount} agents and {ConfiguredAvatarCount} avatars "
                        + "from the settings)",
                    banList.AgentAddresses.Count,
                    banList.AvatarAddresses.Count,
                    Configured.AgentAddresses.Count,
                    Configured.AvatarAddresses.Count
                );
            }

            Volatile.Write(
                ref _snapshot,
                new ArenaBanListSnapshot(banList, bans, DateTimeOffset.UtcNow)
            );
            return true;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static IEnumerable<Address> AddressesOf(IEnumerable<ArenaBan> bans, ArenaBanKind kind) =>
        bans.Where(b => b.Kind == kind).Select(b => b.Address);
}

/// <summary>
/// Told after every refresh of the ban list (<see cref="ArenaBanListRefresher"/>), including
/// the first one at startup, whether or not the ban list changed.
/// </summary>
public interface IArenaBanListObserver
{
    Task OnBanListRefreshedAsync(ArenaBanList banList, CancellationToken cancellationToken);
}

/// <summary>
/// Refreshes <see cref="ArenaBanListProvider"/> from the database once at startup, before the
/// app serves requests, and then every <see cref="Interval"/>, and tells the
/// <see cref="IArenaBanListObserver"/>s after each refresh.
/// </summary>
public sealed class ArenaBanListRefresher : BackgroundService
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    // Bounds the first read, so a database that does not answer delays startup at most this
    // long. The service then starts with the configured bans and keeps trying.
    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(15);

    private readonly ArenaBanListProvider _provider;
    private readonly IReadOnlyList<IArenaBanListObserver> _observers;
    private readonly ILogger<ArenaBanListRefresher> _logger;

    private readonly TimeSpan _startupTimeout;

    public ArenaBanListRefresher(
        ArenaBanListProvider provider,
        IEnumerable<IArenaBanListObserver> observers,
        ILogger<ArenaBanListRefresher> logger,
        TimeSpan interval,
        TimeSpan? startupTimeout = null
    )
    {
        _provider = provider;
        _observers = observers.ToList();
        _logger = logger;
        Interval = interval;
        _startupTimeout = startupTimeout ?? DefaultStartupTimeout;
    }

    public TimeSpan Interval { get; }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_startupTimeout);
        try
        {
            await _provider.RefreshAsync(timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Whatever the database does, start: with the configured bans if it did not answer.
            _logger.LogError(
                ex,
                "Could not read the arena ban list from the database within {Timeout}; "
                    + "starting with the bans read so far",
                _startupTimeout
            );
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await NotifyAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await _provider.RefreshAsync(stoppingToken);
            await NotifyAsync(stoppingToken);
        }
    }

    private async Task NotifyAsync(CancellationToken cancellationToken)
    {
        var banList = _provider.Current;
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnBanListRefreshedAsync(banList, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "{Observer} failed after an arena ban list refresh", observer);
            }
        }
    }

    /// <summary>
    /// Reads <c>ArenaBan__RefreshSeconds</c>, 60 by default. Throws
    /// <see cref="FormatException"/> unless it is a positive number of seconds.
    /// </summary>
    public static TimeSpan IntervalFromConfiguration(IConfiguration configuration)
    {
        var value = configuration
            .GetSection(ArenaBanList.SectionName)
            .GetSection(ArenaBanList.RefreshSecondsKey)
            .Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultInterval;
        }

        if (
            !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0
        )
        {
            throw new FormatException(
                $"{ArenaBanList.SectionName}:{ArenaBanList.RefreshSecondsKey} must be a positive "
                    + $"number of seconds, not '{value}'."
            );
        }

        return TimeSpan.FromSeconds(seconds);
    }
}

public static class ArenaBanListServiceCollectionExtensions
{
    /// <summary>
    /// Registers the ban list: the bans in the <c>ArenaBan</c> settings of
    /// <paramref name="configuration"/> together with the database bans, refreshed in the
    /// background (<see cref="ArenaBanListRefresher"/>). <see cref="IArenaBanListSource"/>
    /// resolves to the <see cref="ArenaBanListProvider"/>. Needs <see cref="ArenaDbContext"/>.
    /// </summary>
    public static IServiceCollection AddArenaBanList(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var configured = ArenaBanList.FromConfiguration(configuration);
        var interval = ArenaBanListRefresher.IntervalFromConfiguration(configuration);

        services.AddScoped<IArenaBanRepository, ArenaBanRepository>();
        services.AddSingleton(provider => new ArenaBanListProvider(
            configured,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<ArenaBanListProvider>>()
        ));
        services.AddSingleton<IArenaBanListSource>(provider =>
            provider.GetRequiredService<ArenaBanListProvider>()
        );
        services.AddSingleton(provider => new ArenaBanListRefresher(
            provider.GetRequiredService<ArenaBanListProvider>(),
            provider.GetServices<IArenaBanListObserver>(),
            provider.GetRequiredService<ILogger<ArenaBanListRefresher>>(),
            interval
        ));
        services.AddHostedService(provider => provider.GetRequiredService<ArenaBanListRefresher>());
        return services;
    }
}
