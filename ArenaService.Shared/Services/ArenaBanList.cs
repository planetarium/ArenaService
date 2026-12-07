using System.Globalization;
using ArenaService.Shared.Extensions;
using Libplanet.Crypto;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ArenaService.Shared.Services;

/// <summary>
/// Agents and avatars that operators have shut out of the arena, read from the
/// <c>ArenaBan</c> configuration section:
/// <c>ArenaBan__AgentAddresses</c> and <c>ArenaBan__AvatarAddresses</c>, each a comma
/// separated list (or a configuration array, <c>ArenaBan__AgentAddresses__0</c>, ...).
/// Case and a <c>0x</c> prefix do not matter. Both are empty by default, which bans no one.
/// <para>
/// An avatar is banned if it is listed or if it is one of the three avatar slots of a listed
/// agent, so banning an agent bans all of its avatars.
/// </para>
/// </summary>
public sealed class ArenaBanList
{
    public const string SectionName = "ArenaBan";
    public const string AgentAddressesKey = "AgentAddresses";
    public const string AvatarAddressesKey = "AvatarAddresses";

    private const int AvatarSlotCount = 3;
    private const string AvatarDeriveFormat = "avatar-state-{0}";

    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    public static readonly ArenaBanList Empty = new([], []);

    private readonly HashSet<Address> _agents;
    private readonly HashSet<Address> _avatars;

    public ArenaBanList(IEnumerable<Address> agentAddresses, IEnumerable<Address> avatarAddresses)
    {
        AgentAddresses = agentAddresses.Distinct().ToList();
        AvatarAddresses = avatarAddresses.Distinct().ToList();
        _agents = AgentAddresses.ToHashSet();
        _avatars = AvatarAddresses
            .Concat(AgentAddresses.SelectMany(AvatarsOf))
            .ToHashSet();
    }

    /// <summary>The agent addresses as configured.</summary>
    public IReadOnlyList<Address> AgentAddresses { get; }

    /// <summary>The avatar addresses as configured.</summary>
    public IReadOnlyList<Address> AvatarAddresses { get; }

    /// <summary>
    /// Every banned avatar: the configured ones and the avatar slots of the configured agents.
    /// </summary>
    public IReadOnlyCollection<Address> BannedAvatarAddresses => _avatars;

    public bool IsEmpty => _agents.Count == 0 && _avatars.Count == 0;

    public bool IsAgentBanned(Address agentAddress) => _agents.Contains(agentAddress);

    public bool IsAvatarBanned(Address avatarAddress) => _avatars.Contains(avatarAddress);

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

public static class ArenaBanListServiceCollectionExtensions
{
    /// <summary>Registers the <see cref="ArenaBanList"/> read from <paramref name="configuration"/>.</summary>
    public static IServiceCollection AddArenaBanList(
        this IServiceCollection services,
        IConfiguration configuration
    ) => services.AddSingleton(ArenaBanList.FromConfiguration(configuration));
}
