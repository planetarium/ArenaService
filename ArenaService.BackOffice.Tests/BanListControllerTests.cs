using ArenaService.BackOffice.Controllers;
using ArenaService.BackOffice.Models;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace ArenaService.BackOffice.Tests;

public class BanListControllerTests
{
    [Fact]
    public void GetBanList_ReturnsTheConfiguredAddresses()
    {
        var agent = new PrivateKey().Address;
        var avatar = new PrivateKey().Address;
        var controller = new BanListController(new ArenaBanList([agent], [avatar]));

        var ok = Assert.IsType<OkObjectResult>(controller.GetBanList().Result);
        var payload = Assert.IsType<ApiResponse<BanListDto>>(ok.Value);

        Assert.True(payload.Success);
        Assert.Equal([agent.ToString().ToLower()], payload.Data!.AgentAddresses);
        Assert.Equal([avatar.ToString().ToLower()], payload.Data.AvatarAddresses);
    }

    [Fact]
    public void GetBanList_IsEmptyByDefault()
    {
        var controller = new BanListController(ArenaBanList.Empty);

        var ok = Assert.IsType<OkObjectResult>(controller.GetBanList().Result);
        var payload = Assert.IsType<ApiResponse<BanListDto>>(ok.Value);

        Assert.Empty(payload.Data!.AgentAddresses);
        Assert.Empty(payload.Data.AvatarAddresses);
    }

    [Fact]
    public void BanList_NeedsTheApiKey()
    {
        var authorize = Assert.Single(
            typeof(BanListController).GetCustomAttributes(typeof(AuthorizeAttribute), true)
        );
        Assert.Equal(
            ArenaService.BackOffice.Authentication.ApiKeyAuthenticationDefaults.AuthenticationScheme,
            ((AuthorizeAttribute)authorize).AuthenticationSchemes
        );
    }
}
