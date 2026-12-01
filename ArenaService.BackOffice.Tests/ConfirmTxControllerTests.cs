using ArenaService.BackOffice.Controllers;
using ArenaService.BackOffice.Models;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.BattleTicket;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Models.RefreshTicket;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ArenaService.BackOffice.Tests;

public class ConfirmTxControllerTests
{
    private readonly Mock<IBattleRepository> _battleRepo = new();
    private readonly Mock<ITicketRepository> _ticketRepo = new();
    private readonly ConfirmTxController _controller;

    public ConfirmTxControllerTests()
    {
        _controller = new ConfirmTxController(
            _battleRepo.Object,
            _ticketRepo.Object,
            NullLogger<ConfirmTxController>.Instance
        );
    }

    [Fact]
    public async Task GetUnreviewedBattles_ShouldLowerCaseAvatarAddress()
    {
        var address = new PrivateKey().Address;
        _battleRepo
            .Setup(r => r.GetUnReviewedBattlesAsync())
            .ReturnsAsync(new List<Battle> { new() { Id = 7, AvatarAddress = address, SeasonId = 1, RoundId = 2, Token = "token" } });

        var ok = Assert.IsType<OkObjectResult>((await _controller.GetUnreviewedBattles()).Result);
        var payload = Assert.IsType<ApiResponse<List<BattleDto>>>(ok.Value);

        Assert.Equal(address.ToString().ToLower(), payload.Data![0].AvatarAddress);
    }

    [Fact]
    public async Task GetUnreviewedTicketPurchases_ShouldMergeBothTicketTypes()
    {
        _ticketRepo
            .Setup(r => r.GetUnReviewedBattleTicketPurchasesAsync())
            .ReturnsAsync(new List<BattleTicketPurchaseLog>
            {
                new() { Id = 1, AvatarAddress = new PrivateKey().Address }
            });
        _ticketRepo
            .Setup(r => r.GetUnReviewedRefreshTicketPurchasesAsync())
            .ReturnsAsync(new List<RefreshTicketPurchaseLog>
            {
                new() { Id = 2, AvatarAddress = new PrivateKey().Address }
            });

        var ok = Assert.IsType<OkObjectResult>((await _controller.GetUnreviewedTicketPurchases()).Result);
        var payload = Assert.IsType<ApiResponse<List<TicketPurchaseLogDto>>>(ok.Value);

        Assert.Equal(2, payload.Data!.Count);
        Assert.Contains(payload.Data!, d => d.TicketType == "battle");
        Assert.Contains(payload.Data!, d => d.TicketType == "refresh");
    }

    [Fact]
    public async Task MarkBattleAsReviewed_ShouldUpdateBattle()
    {
        _battleRepo
            .Setup(r => r.UpdateBattle(3, It.IsAny<Action<Battle>>()))
            .ReturnsAsync(new Battle { Id = 3, Token = "token" });

        Assert.IsType<OkObjectResult>((await _controller.MarkBattleAsReviewed(3)).Result);
        _battleRepo.Verify(r => r.UpdateBattle(3, It.IsAny<Action<Battle>>()), Times.Once);
    }

    [Theory]
    [InlineData("battle", TicketPurchaseType.BATTLE)]
    [InlineData("BATTLE", TicketPurchaseType.BATTLE)]
    [InlineData("refresh", TicketPurchaseType.REFRESH)]
    [InlineData("Refresh", TicketPurchaseType.REFRESH)]
    public async Task MarkTicketPurchaseAsReviewed_MarksTheLogOfThatType(
        string type,
        TicketPurchaseType ticketType
    )
    {
        _ticketRepo
            .Setup(r => r.MarkTicketPurchaseReviewedAsync(ticketType, 5))
            .ReturnsAsync(TicketPurchaseReviewResult.Reviewed);

        Assert.IsType<OkObjectResult>((await _controller.MarkTicketPurchaseAsReviewed(5, type)).Result);
        _ticketRepo.Verify(r => r.MarkTicketPurchaseReviewedAsync(ticketType, 5), Times.Once);
        _ticketRepo.Verify(
            r => r.MarkTicketPurchaseReviewedAsync(It.IsNotIn(ticketType), It.IsAny<int>()),
            Times.Never
        );
    }

    [Theory]
    [InlineData(TicketPurchaseReviewResult.TxBoughtTickets)]
    [InlineData(TicketPurchaseReviewResult.TxSettledByAnotherPurchase)]
    public async Task MarkTicketPurchaseAsReviewed_WhenTheTxIsAccountedFor_ReturnsConflict(
        TicketPurchaseReviewResult result
    )
    {
        _ticketRepo
            .Setup(r => r.MarkTicketPurchaseReviewedAsync(TicketPurchaseType.BATTLE, 8))
            .ReturnsAsync(result);

        var response = await _controller.MarkTicketPurchaseAsReviewed(8, "battle");

        Assert.IsType<ConflictObjectResult>(response.Result);
    }

    [Fact]
    public async Task MarkTicketPurchaseAsReviewed_WhenNotFound_ReturnsNotFound()
    {
        _ticketRepo
            .Setup(r => r.MarkTicketPurchaseReviewedAsync(TicketPurchaseType.REFRESH, 9))
            .ReturnsAsync(TicketPurchaseReviewResult.NotFound);

        var response = await _controller.MarkTicketPurchaseAsReviewed(9, "refresh");

        Assert.IsType<NotFoundObjectResult>(response.Result);
    }

    [Fact]
    public async Task MarkTicketPurchaseAsReviewed_WithUnknownType_ShouldReturnBadRequest()
    {
        var result = await _controller.MarkTicketPurchaseAsReviewed(7, "foo");

        Assert.IsType<BadRequestObjectResult>(result.Result);
        _ticketRepo.Verify(
            r => r.MarkTicketPurchaseReviewedAsync(It.IsAny<TicketPurchaseType>(), It.IsAny<int>()),
            Times.Never
        );
    }
}
