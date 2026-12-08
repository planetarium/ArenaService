namespace ArenaService.Filter;

using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

/// <summary>
/// Answers 403 <c>BANNED</c> to every API request from or about a banned agent or avatar
/// (<see cref="ArenaBanList"/>): the agent (<c>address</c>) and avatar (<c>avatar_address</c>)
/// the ES256K token was authenticated for, and any route value or query parameter named
/// <c>...AvatarAddress</c> or <c>...AgentAddress</c> (e.g. <c>GET /users/{avatarAddress}</c>,
/// <c>POST /battle/token?opponentAvatarAddress=</c>). It is registered as a global filter
/// (<see cref="Startup.AddApiFilters"/>) so every controller action is covered, and runs
/// before model binding and before the controller is created.
/// </summary>
public class ArenaBanFilter : IAuthorizationFilter
{
    public const string BannedMessage = "BANNED";

    private readonly IArenaBanListSource _banList;
    private readonly ILogger<ArenaBanFilter> _logger;

    public ArenaBanFilter(IArenaBanListSource banList, ILogger<ArenaBanFilter> logger)
    {
        _banList = banList;
        _logger = logger;
    }

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var banList = _banList.Current;
        if (banList.IsEmpty)
        {
            return;
        }

        var agents = new List<Address?>();
        var avatars = new List<Address?>();

        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            agents.Add(ParseOrNull(user.FindFirst("address")?.Value));
            avatars.Add(ParseOrNull(user.FindFirst("avatar_address")?.Value));
        }

        foreach (var (key, value) in context.RouteData.Values)
        {
            Collect(key, value?.ToString(), agents, avatars);
        }

        foreach (var (key, values) in context.HttpContext.Request.Query)
        {
            foreach (var value in values)
            {
                Collect(key, value, agents, avatars);
            }
        }

        if (banList.FindBanned(agents, avatars) is not { } banned)
        {
            return;
        }

        _logger.LogWarning(
            "Refused {Method} {Path}: {Banned} is on the arena ban list",
            context.HttpContext.Request.Method,
            context.HttpContext.Request.Path,
            banned
        );
        context.Result = new ObjectResult(BannedMessage)
        {
            StatusCode = StatusCodes.Status403Forbidden,
        };
    }

    private static void Collect(
        string key,
        string? value,
        List<Address?> agents,
        List<Address?> avatars
    )
    {
        if (key.EndsWith("AvatarAddress", StringComparison.OrdinalIgnoreCase))
        {
            avatars.Add(ParseOrNull(value));
        }
        else if (key.EndsWith("AgentAddress", StringComparison.OrdinalIgnoreCase))
        {
            agents.Add(ParseOrNull(value));
        }
    }

    private static Address? ParseOrNull(string? value) =>
        ArenaBanList.TryParseAddress(value, out var address) ? address : null;
}
