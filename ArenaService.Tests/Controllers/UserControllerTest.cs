namespace ArenaService.Tests.Controllers;

using System.Security.Claims;
using ArenaService.Controllers;
using ArenaService.Shared.Dtos;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Services;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

public class UserControllerTest
{
    private readonly Mock<IUserRepository> _mockUserRepo;
    private readonly Mock<ISeasonRepository> _mockSeasonRepo;
    private readonly Mock<IMedalRepository> _mockMedalRepo;
    private readonly Mock<ISeasonService> _mockSeasonService;
    private readonly Mock<IParticipateService> _mockParticipateService;
    private readonly Mock<ISeasonCacheRepository> _mockSeasonCacheRepo;
    private readonly UserController _controller;

    public UserControllerTest()
    {
        _mockUserRepo = new Mock<IUserRepository>();
        _mockSeasonRepo = new Mock<ISeasonRepository>();
        _mockMedalRepo = new Mock<IMedalRepository>();
        _mockSeasonService = new Mock<ISeasonService>();
        _mockParticipateService = new Mock<IParticipateService>();
        _mockSeasonCacheRepo = new Mock<ISeasonCacheRepository>();

        _controller = new UserController(
            _mockUserRepo.Object,
            _mockSeasonService.Object,
            _mockSeasonRepo.Object,
            _mockMedalRepo.Object,
            _mockParticipateService.Object,
            _mockSeasonCacheRepo.Object
        );

        // Mock HttpContext for the controller
        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                new[] { new Claim("avatarAddress", "0x123"), new Claim("agentAddress", "0x456") }
            )
        );
        _controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
    }

    [Fact]
    public async Task Register_ReturnsBadRequest_WhenInvalidAddress()
    {
        // Arrange
        var userRequest = new UserRegisterRequest
        {
            NameWithHash = "TestUser#1234",
            PortraitId = 1,
            Cp = 100,
            Level = 10
        };

        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                new[]
                {
                    new Claim("avatar_address", new PrivateKey().Address.ToString()), // Different address to simulate invalid case
                    new Claim("address", new PrivateKey().Address.ToString())
                }
            )
        );

        // Act
        var result = await _controller.Register(userRequest);

        // Assert
        var badRequestResult = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal("INVALID_ADDRESS", badRequestResult.Value);
    }

    private void SignIn(Address agent, Address avatar)
    {
        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity(
                new[]
                {
                    new Claim("avatar_address", avatar.ToString()),
                    new Claim("address", agent.ToString())
                }
            )
        );
        _controller.Url = Mock.Of<IUrlHelper>();
    }

    private static string NameWithHash(string name, Address avatar) =>
        $"{name} <size=80%><color=#A68F7E>#{avatar.ToHex().Substring(0, 4)}</color></size>";

    [Fact]
    public async Task Register_AcceptsTheNameTheClientSends()
    {
        var agent = new PrivateKey().Address;
        var avatar = agent.Derive("avatar-state-0");
        SignIn(agent, avatar);
        var name = NameWithHash("Hero123", avatar);
        _mockUserRepo
            .Setup(r =>
                r.AddUserAsync(agent, avatar, name, 10200000, 123456, 250)
            )
            .ReturnsAsync(
                new User
                {
                    AvatarAddress = avatar,
                    AgentAddress = agent,
                    NameWithHash = name,
                }
            );

        var result = await _controller.Register(
            new UserRegisterRequest
            {
                NameWithHash = name,
                PortraitId = 10200000,
                Cp = 123456,
                Level = 250
            }
        );

        Assert.IsType<CreatedResult>(result.Result);
        _mockUserRepo.Verify(r => r.AddUserAsync(agent, avatar, name, 10200000, 123456, 250));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")#{hash}")]
    [InlineData("+cmd #{hash}")]
    [InlineData("-1 #{hash}")]
    [InlineData("@x #{hash}")]
    [InlineData("a,b #{hash}")]
    [InlineData("say \"hi\" #{hash}")]
    [InlineData("two\nlines #{hash}")]
    [InlineData("Faker #0000")]
    [InlineData("")]
    public async Task Register_RejectsUnsafeOrForeignNames(string template)
    {
        var agent = new PrivateKey().Address;
        var avatar = agent.Derive("avatar-state-0");
        SignIn(agent, avatar);
        var hash = avatar.ToHex().Substring(0, 4);
        var name = template.Replace("{hash}", hash);
        if (template == "Faker #0000" && hash == "0000")
        {
            name = "Faker #ffff";
        }

        var result = await _controller.Register(
            new UserRegisterRequest
            {
                NameWithHash = name,
                PortraitId = 1,
                Cp = 1,
                Level = 1
            }
        );

        var badRequest = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal("INVALID_NAME", badRequest.Value);
        _mockUserRepo.Verify(
            r =>
                r.AddUserAsync(
                    It.IsAny<Address>(),
                    It.IsAny<Address>(),
                    It.IsAny<string>(),
                    It.IsAny<int>(),
                    It.IsAny<long>(),
                    It.IsAny<int>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Register_RejectsATooLongName()
    {
        var agent = new PrivateKey().Address;
        var avatar = agent.Derive("avatar-state-0");
        SignIn(agent, avatar);

        var result = await _controller.Register(
            new UserRegisterRequest
            {
                NameWithHash = NameWithHash(new string('a', 200), avatar),
                PortraitId = 1,
                Cp = 1,
                Level = 1
            }
        );

        var badRequest = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal("INVALID_NAME", badRequest.Value);
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, 0)]
    public async Task Register_RejectsImpossibleProfileValues(int portraitId, long cp, int level)
    {
        var agent = new PrivateKey().Address;
        var avatar = agent.Derive("avatar-state-0");
        SignIn(agent, avatar);

        var result = await _controller.Register(
            new UserRegisterRequest
            {
                NameWithHash = NameWithHash("Hero", avatar),
                PortraitId = portraitId,
                Cp = cp,
                Level = level
            }
        );

        var badRequest = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal("INVALID_PROFILE", badRequest.Value);
    }
}
