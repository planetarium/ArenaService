using ArenaService.BackOffice.Authentication;
using ArenaService.BackOffice.Models;
using ArenaService.Shared.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ArenaService.BackOffice.Controllers;

/// <summary>
/// The arena ban list (<see cref="ArenaBanList"/>) this back office runs with. It is set by
/// <c>ArenaBan__AgentAddresses</c> and <c>ArenaBan__AvatarAddresses</c>, so it is read only.
/// </summary>
[ApiController]
[Route("api/ban-list")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme)]
[Produces("application/json")]
public class BanListController : ControllerBase
{
    private readonly ArenaBanList _banList;

    public BanListController(ArenaBanList banList)
    {
        _banList = banList;
    }

    [HttpGet]
    public ActionResult<ApiResponse<BanListDto>> GetBanList() =>
        Ok(
            ApiResponse<BanListDto>.Ok(
                new BanListDto(
                    _banList.AgentAddresses.Select(a => a.ToString().ToLower()).ToList(),
                    _banList.AvatarAddresses.Select(a => a.ToString().ToLower()).ToList()
                )
            )
        );
}
