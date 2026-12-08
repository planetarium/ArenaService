using ArenaService.BackOffice.Authentication;
using ArenaService.BackOffice.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ArenaService.BackOffice.Controllers;

/// <summary>
/// The arena ban list (<see cref="ArenaBanList"/>): the bans in the <c>ArenaBan</c> settings,
/// which are read only, and the bans in the database, which operators add and lift here.
/// Arena service and this back office read the database bans every
/// <c>ArenaBan__RefreshSeconds</c> (60 by default), so a change takes effect within that
/// time without a restart.
/// </summary>
[ApiController]
[Route("api/ban-list")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme)]
[Produces("application/json")]
public class BanListController : ControllerBase
{
    /// <summary>The most addresses, agents and avatars together, one request may carry.</summary>
    public const int MaxAddressesPerRequest = 10_000;

    // How many invalid entries the error message spells out; Data lists all of them.
    private const int InvalidEntriesInMessage = 20;
    private const int MaxEntryLengthInReport = 64;

    private readonly ArenaBanListProvider _provider;
    private readonly IArenaBanRepository _repository;
    private readonly ILogger<BanListController> _logger;

    public BanListController(
        ArenaBanListProvider provider,
        IArenaBanRepository repository,
        ILogger<BanListController> logger
    )
    {
        _provider = provider;
        _repository = repository;
        _logger = logger;
    }

    /// <summary>
    /// The ban list in force: the settings and the database bans together. The database is
    /// read first; if that fails, the last list read is returned (see <c>refreshedAt</c>).
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<BanListDto>>> GetBanList(
        CancellationToken cancellationToken
    )
    {
        await _provider.RefreshAsync(cancellationToken);
        return Ok(ApiResponse<BanListDto>.Ok(ToDto(_provider.Configured, _provider.Snapshot)));
    }

    /// <summary>
    /// Bans agents and avatars. Every address must be valid, or nothing is banned and the
    /// invalid entries are listed. Addresses that are banned already are skipped.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<AddBansResultDto>>> AddBans(
        [FromBody] AddBansRequest request,
        CancellationToken cancellationToken
    )
    {
        if (CheckCount(request.AgentAddresses, request.AvatarAddresses) is { } error)
        {
            return BadRequest(ApiResponse<AddBansResultDto>.Error(error));
        }

        if (Parse(request.AgentAddresses, request.AvatarAddresses) is not { } parsed)
        {
            return InvalidAddresses(request.AgentAddresses, request.AvatarAddresses);
        }

        var (agents, avatars) = parsed;

        var added = await _repository.AddBansAsync(
            agents,
            avatars,
            Normalize(request.Reason),
            Normalize(request.CreatedBy),
            cancellationToken
        );
        _logger.LogInformation(
            "Banned {AgentCount} agents and {AvatarCount} avatars from the arena (by {CreatedBy})",
            added.Agents.Count,
            added.Avatars.Count,
            Normalize(request.CreatedBy)
        );
        await _provider.RefreshAsync(cancellationToken);

        var skippedAgents = (request.AgentAddresses?.Count ?? 0) - added.Agents.Count;
        var skippedAvatars = (request.AvatarAddresses?.Count ?? 0) - added.Avatars.Count;
        return Ok(
            ApiResponse<AddBansResultDto>.Ok(
                new AddBansResultDto(
                    added.Count,
                    skippedAgents + skippedAvatars,
                    added.Agents.Count,
                    added.Avatars.Count,
                    skippedAgents,
                    skippedAvatars
                ),
                $"Banned {added.Count} addresses; {skippedAgents + skippedAvatars} were banned already."
            )
        );
    }

    /// <summary>
    /// Lifts database bans. Every address must be valid, or nothing is changed and the invalid
    /// entries are listed. Bans from the ArenaBan settings cannot be lifted here; such
    /// addresses are reported back.
    /// </summary>
    [HttpPost("remove")]
    public async Task<ActionResult<ApiResponse<RemoveBansResultDto>>> RemoveBans(
        [FromBody] RemoveBansRequest request,
        CancellationToken cancellationToken
    )
    {
        if (CheckCount(request.AgentAddresses, request.AvatarAddresses) is { } error)
        {
            return BadRequest(ApiResponse<RemoveBansResultDto>.Error(error));
        }

        if (Parse(request.AgentAddresses, request.AvatarAddresses) is not { } parsed)
        {
            return InvalidAddresses(request.AgentAddresses, request.AvatarAddresses);
        }

        var (agents, avatars) = parsed;

        var removed = await _repository.RemoveBansAsync(
            agents,
            avatars,
            Normalize(request.RemovedBy),
            cancellationToken
        );
        _logger.LogInformation(
            "Lifted the arena bans of {AgentCount} agents and {AvatarCount} avatars (by {RemovedBy})",
            removed.Agents.Count,
            removed.Avatars.Count,
            Normalize(request.RemovedBy)
        );
        await _provider.RefreshAsync(cancellationToken);

        var configured = _provider.Configured;
        var configAgents = agents.Where(configured.IsAgentBanned).ToList();
        var configAvatars = avatars.Where(configured.IsAvatarListed).ToList();
        var removedAgents = removed.Agents.ToHashSet();
        var removedAvatars = removed.Avatars.ToHashSet();
        var notBanned =
            agents.Count(a => !removedAgents.Contains(a) && !configured.IsAgentBanned(a))
            + avatars.Count(a => !removedAvatars.Contains(a) && !configured.IsAvatarListed(a));

        // Avatars purged from the current rankings while banned are not put back; they rank
        // again from their next battle, or when the ranking cache is rebuilt.
        var message = $"Lifted {removed.Count} bans.";
        if (configAgents.Count + configAvatars.Count > 0)
        {
            message +=
                $" {configAgents.Count + configAvatars.Count} addresses are banned by the "
                + "ArenaBan settings and stay banned until they are taken out of them.";
        }

        return Ok(
            ApiResponse<RemoveBansResultDto>.Ok(
                new RemoveBansResultDto(
                    removed.Count,
                    notBanned,
                    removed.Agents.Count,
                    removed.Avatars.Count,
                    configAgents.Select(Format).ToList(),
                    configAvatars.Select(Format).ToList()
                ),
                message
            )
        );
    }

    private static BanListDto ToDto(ArenaBanList configured, ArenaBanListSnapshot snapshot)
    {
        var entries = new List<BanListEntryDto>();
        AddEntries(entries, "agent", configured.AgentAddresses, snapshot, ArenaBanKind.AGENT);
        AddEntries(entries, "avatar", configured.AvatarAddresses, snapshot, ArenaBanKind.AVATAR);
        return new BanListDto(
            snapshot.BanList.AgentAddresses.Select(Format).ToList(),
            snapshot.BanList.AvatarAddresses.Select(Format).ToList(),
            entries,
            snapshot.RefreshedAt
        );
    }

    private static void AddEntries(
        List<BanListEntryDto> entries,
        string kindName,
        IReadOnlyList<Address> configured,
        ArenaBanListSnapshot snapshot,
        ArenaBanKind kind
    )
    {
        var databaseBans = snapshot
            .DatabaseBans.Where(b => b.Kind == kind)
            .GroupBy(b => b.Address)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var address in configured)
        {
            databaseBans.Remove(address, out var ban);
            entries.Add(
                new BanListEntryDto(
                    kindName,
                    Format(address),
                    ban is null ? ["config"] : ["config", "db"],
                    ban?.Reason,
                    ban?.CreatedBy,
                    ban?.CreatedAt
                )
            );
        }

        foreach (var ban in databaseBans.Values.OrderBy(b => b.Id))
        {
            entries.Add(
                new BanListEntryDto(
                    kindName,
                    Format(ban.Address),
                    ["db"],
                    ban.Reason,
                    ban.CreatedBy,
                    ban.CreatedAt
                )
            );
        }
    }

    /// <summary>
    /// Parses both lists, or returns null if any entry is not an address. The addresses come
    /// back without duplicates.
    /// </summary>
    private static (List<Address> Agents, List<Address> Avatars)? Parse(
        List<string>? agentAddresses,
        List<string>? avatarAddresses
    )
    {
        var agents = new List<Address>();
        var avatars = new List<Address>();
        foreach (var entry in agentAddresses ?? [])
        {
            if (!ArenaBanList.TryParseAddress(entry, out var address))
            {
                return null;
            }

            agents.Add(address);
        }

        foreach (var entry in avatarAddresses ?? [])
        {
            if (!ArenaBanList.TryParseAddress(entry, out var address))
            {
                return null;
            }

            avatars.Add(address);
        }

        return (agents.Distinct().ToList(), avatars.Distinct().ToList());
    }

    private static string? CheckCount(List<string>? agentAddresses, List<string>? avatarAddresses) =>
        ((agentAddresses?.Count ?? 0) + (avatarAddresses?.Count ?? 0)) switch
        {
            0 => "Give at least one address in agentAddresses or avatarAddresses.",
            > MaxAddressesPerRequest and var total =>
                $"At most {MaxAddressesPerRequest} addresses can be sent at once, not {total}.",
            _ => null,
        };

    private BadRequestObjectResult InvalidAddresses(
        List<string>? agentAddresses,
        List<string>? avatarAddresses
    )
    {
        var invalid = InvalidEntries("agentAddresses", agentAddresses)
            .Concat(InvalidEntries("avatarAddresses", avatarAddresses))
            .ToList();
        var message =
            $"{invalid.Count} entries are not addresses (40 hexadecimal digits, 0x optional); "
            + "nothing was changed: "
            + string.Join(", ", invalid.Take(InvalidEntriesInMessage));
        if (invalid.Count > InvalidEntriesInMessage)
        {
            message += $", and {invalid.Count - InvalidEntriesInMessage} more";
        }

        return BadRequest(
            new ApiResponse<List<string>>
            {
                Success = false,
                Message = message,
                Data = invalid,
            }
        );
    }

    private static IEnumerable<string> InvalidEntries(string field, List<string>? entries) =>
        (entries ?? [])
            .Select((entry, index) => (entry, index))
            .Where(e => !ArenaBanList.TryParseAddress(e.entry, out _))
            .Select(e => $"{field}[{e.index}]: '{Truncate(e.entry)}'");

    private static string Truncate(string? entry) =>
        entry is null ? "null"
        : entry.Length <= MaxEntryLengthInReport ? entry
        : entry[..MaxEntryLengthInReport] + "...";

    private static string? Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Format(Address address) => address.ToString().ToLower();
}
