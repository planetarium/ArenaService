using ArenaService.BackOffice.Controllers;
using ArenaService.BackOffice.Models;
using ArenaService.Shared.Extensions;
using ArenaService.Shared.Models;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using ArenaService.Shared.Services;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ArenaService.BackOffice.Tests;

public class BanListControllerTests
{
    private readonly InMemoryArenaBanRepository _repository = new();

    private (BanListController Controller, ArenaBanListProvider Provider) Create(
        ArenaBanList? configured = null
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IArenaBanRepository>(_repository);
        var provider = new ArenaBanListProvider(
            configured ?? ArenaBanList.Empty,
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ArenaBanListProvider>.Instance
        );
        return (
            new BanListController(provider, _repository, NullLogger<BanListController>.Instance),
            provider
        );
    }

    private static string Lower(Address address) => address.ToString().ToLower();

    private static T Ok<T>(ActionResult<ApiResponse<T>> result)
    {
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<ApiResponse<T>>(ok.Value);
        Assert.True(payload.Success);
        return payload.Data!;
    }

    private static ApiResponse<List<string>> InvalidAddresses<T>(
        ActionResult<ApiResponse<T>> result
    )
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        var payload = Assert.IsType<ApiResponse<List<string>>>(bad.Value);
        Assert.False(payload.Success);
        return payload;
    }

    private static string BadRequestMessage<T>(ActionResult<ApiResponse<T>> result)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        return Assert.IsType<ApiResponse<T>>(bad.Value).Message!;
    }

    [Fact]
    public async Task GetBanList_ReturnsTheConfiguredAddresses()
    {
        var agent = new PrivateKey().Address;
        var avatar = new PrivateKey().Address;
        var (controller, _) = Create(new ArenaBanList([agent], [avatar]));

        var data = Ok(await controller.GetBanList(CancellationToken.None));

        Assert.Equal([Lower(agent)], data.AgentAddresses);
        Assert.Equal([Lower(avatar)], data.AvatarAddresses);
        Assert.Equal(
            [("agent", Lower(agent), "config"), ("avatar", Lower(avatar), "config")],
            data.Entries.Select(e => (e.Kind, e.Address, string.Join(",", e.Sources)))
        );
        Assert.NotNull(data.RefreshedAt);
    }

    [Fact]
    public async Task GetBanList_IsEmptyByDefault()
    {
        var (controller, _) = Create();

        var data = Ok(await controller.GetBanList(CancellationToken.None));

        Assert.Empty(data.AgentAddresses);
        Assert.Empty(data.AvatarAddresses);
        Assert.Empty(data.Entries);
    }

    [Fact]
    public async Task GetBanList_ListsTheSettingsAndTheDatabaseBansTogether()
    {
        var configAgent = new PrivateKey().Address;
        var bothAgent = new PrivateKey().Address;
        var dbAvatar = new PrivateKey().Address;
        var (controller, _) = Create(new ArenaBanList([configAgent, bothAgent], []));
        await _repository.AddBansAsync([bothAgent], [dbAvatar], "bot", "ops");

        var data = Ok(await controller.GetBanList(CancellationToken.None));

        Assert.Equal([Lower(configAgent), Lower(bothAgent)], data.AgentAddresses);
        Assert.Equal([Lower(dbAvatar)], data.AvatarAddresses);
        var both = Assert.Single(data.Entries, e => e.Address == Lower(bothAgent));
        Assert.Equal(["config", "db"], both.Sources);
        Assert.Equal("bot", both.Reason);
        Assert.Equal("ops", both.CreatedBy);
        var avatar = Assert.Single(data.Entries, e => e.Address == Lower(dbAvatar));
        Assert.Equal("avatar", avatar.Kind);
        Assert.Equal(["db"], avatar.Sources);
        Assert.Equal(3, data.Entries.Count);
    }

    [Fact]
    public async Task AddBans_BansAnyCaseWithOrWithoutThePrefix_AndAppliesAtOnce()
    {
        var agent = new PrivateKey().Address;
        var avatar = new PrivateKey().Address;
        var (controller, provider) = Create();

        var result = Ok(
            await controller.AddBans(
                new AddBansRequest
                {
                    AgentAddresses = [agent.ToHex().ToUpper()],
                    AvatarAddresses = [$" 0X{avatar.ToHex()} "],
                    Reason = "bot accounts",
                    CreatedBy = "ops",
                },
                CancellationToken.None
            )
        );

        Assert.Equal(new AddBansResultDto(2, 0, 1, 1, 0, 0), result);
        Assert.True(provider.Current.IsAgentBanned(agent));
        Assert.True(provider.Current.IsAvatarBanned(avatar));
        // Banning an agent bans its avatar slots.
        for (var slot = 0; slot < 3; slot++)
        {
            Assert.True(provider.Current.IsAvatarBanned(agent.Derive($"avatar-state-{slot}")));
        }

        var ban = Assert.Single(_repository.Rows, r => r.Address == agent);
        Assert.Equal("bot accounts", ban.Reason);
        Assert.Equal("ops", ban.CreatedBy);
    }

    [Fact]
    public async Task AddBans_IsIdempotent()
    {
        var agents = Enumerable.Range(0, 3).Select(_ => new PrivateKey().Address).ToList();
        var (controller, _) = Create();
        var request = new AddBansRequest
        {
            AgentAddresses = agents.Select(a => a.ToString()).Append(Lower(agents[0])).ToList(),
        };

        var first = Ok(await controller.AddBans(request, CancellationToken.None));
        var second = Ok(await controller.AddBans(request, CancellationToken.None));

        // The duplicate in the request is counted as skipped.
        Assert.Equal(new AddBansResultDto(3, 1, 3, 0, 1, 0), first);
        Assert.Equal(new AddBansResultDto(0, 4, 0, 0, 4, 0), second);
        Assert.Equal(3, _repository.Rows.Count);
    }

    [Fact]
    public async Task AddBans_RejectsTheWholeRequestIfAnyAddressIsInvalid()
    {
        var good = new PrivateKey().Address;
        var (controller, _) = Create();

        var payload = InvalidAddresses(
            await controller.AddBans(
                new AddBansRequest
                {
                    AgentAddresses = [good.ToString(), "0x1234", ""],
                    AvatarAddresses = [good.ToHex() + "zz", good.ToHex()],
                },
                CancellationToken.None
            )
        );

        Assert.Equal(
            [
                "agentAddresses[1]: '0x1234'",
                "agentAddresses[2]: ''",
                $"avatarAddresses[0]: '{good.ToHex()}zz'",
            ],
            payload.Data
        );
        Assert.Contains("3 entries are not addresses", payload.Message);
        Assert.Contains("agentAddresses[1]: '0x1234'", payload.Message);
        Assert.Empty(_repository.Rows);
    }

    [Fact]
    public async Task AddBans_NeedsAnAddress()
    {
        var (controller, _) = Create();

        Assert.Contains(
            "at least one address",
            BadRequestMessage(
                await controller.AddBans(new AddBansRequest(), CancellationToken.None)
            )
        );
    }

    [Fact]
    public async Task AddBans_TakesFiveThousandAddresses_ButNotMoreThanTheLimit()
    {
        var (controller, provider) = Create();
        var agents = Enumerable
            .Range(0, 5_000)
            .Select(i => new Address(BitConverter.GetBytes(i).Concat(new byte[16]).ToArray()))
            .ToList();

        var result = Ok(
            await controller.AddBans(
                new AddBansRequest { AgentAddresses = agents.Select(a => a.ToHex()).ToList() },
                CancellationToken.None
            )
        );
        Assert.Equal(5_000, result.Added);
        Assert.Equal(5_000, provider.Current.AgentAddresses.Count);

        var tooMany = Enumerable
            .Repeat(agents[0].ToHex(), BanListController.MaxAddressesPerRequest + 1)
            .ToList();
        Assert.Contains(
            "At most",
            BadRequestMessage(
                await controller.AddBans(
                    new AddBansRequest { AgentAddresses = tooMany },
                    CancellationToken.None
                )
            )
        );
    }

    [Fact]
    public async Task RemoveBans_LiftsDatabaseBans_AndIsIdempotent()
    {
        var agent = new PrivateKey().Address;
        var avatar = new PrivateKey().Address;
        var (controller, provider) = Create();
        await controller.AddBans(
            new AddBansRequest { AgentAddresses = [agent.ToHex()], AvatarAddresses = [avatar.ToHex()] },
            CancellationToken.None
        );
        var request = new RemoveBansRequest
        {
            AgentAddresses = [agent.ToHex().ToUpper()],
            AvatarAddresses = [avatar.ToString()],
            RemovedBy = "ops",
        };

        var first = Ok(await controller.RemoveBans(request, CancellationToken.None));
        var second = Ok(await controller.RemoveBans(request, CancellationToken.None));

        Assert.Equal((2, 0, 1, 1), (first.Removed, first.NotBanned, first.RemovedAgents, first.RemovedAvatars));
        Assert.Equal((0, 2), (second.Removed, second.NotBanned));
        Assert.False(provider.Current.IsAgentBanned(agent));
        Assert.False(provider.Current.IsAvatarBanned(avatar));
        // The rows are kept as a record of the lifted bans.
        Assert.All(_repository.Rows, r => Assert.Equal("ops", r.RemovedBy));
        Assert.All(_repository.Rows, r => Assert.NotNull(r.RemovedAt));
    }

    [Fact]
    public async Task RemoveBans_ReportsBansFromTheSettings()
    {
        var configAgent = new PrivateKey().Address;
        var configAvatar = new PrivateKey().Address;
        var (controller, provider) = Create(new ArenaBanList([configAgent], [configAvatar]));
        await controller.AddBans(
            new AddBansRequest { AgentAddresses = [configAgent.ToHex()] },
            CancellationToken.None
        );

        var result = Ok(
            await controller.RemoveBans(
                new RemoveBansRequest
                {
                    AgentAddresses = [configAgent.ToHex()],
                    AvatarAddresses = [configAvatar.ToHex(), new PrivateKey().Address.ToHex()],
                },
                CancellationToken.None
            )
        );

        // The database ban of configAgent is lifted, but the settings still ban both.
        Assert.Equal(1, result.Removed);
        Assert.Equal(1, result.NotBanned);
        Assert.Equal([Lower(configAgent)], result.ConfigAgentAddresses);
        Assert.Equal([Lower(configAvatar)], result.ConfigAvatarAddresses);
        Assert.True(provider.Current.IsAgentBanned(configAgent));
        Assert.True(provider.Current.IsAvatarBanned(configAvatar));
    }

    [Fact]
    public async Task RemoveBans_RejectsTheWholeRequestIfAnyAddressIsInvalid()
    {
        var agent = new PrivateKey().Address;
        var (controller, provider) = Create();
        await controller.AddBans(
            new AddBansRequest { AgentAddresses = [agent.ToHex()] },
            CancellationToken.None
        );

        var payload = InvalidAddresses(
            await controller.RemoveBans(
                new RemoveBansRequest { AgentAddresses = [agent.ToHex(), "nope"] },
                CancellationToken.None
            )
        );

        Assert.Equal(["agentAddresses[1]: 'nope'"], payload.Data);
        Assert.True(provider.Current.IsAgentBanned(agent));
        Assert.All(_repository.Rows, r => Assert.Null(r.RemovedAt));
    }

    [Fact]
    public async Task ABanLiftedAndAddedAgain_IsActiveWithTheNewReason()
    {
        var agent = new PrivateKey().Address;
        var (controller, provider) = Create();
        await controller.AddBans(
            new AddBansRequest { AgentAddresses = [agent.ToHex()], Reason = "first" },
            CancellationToken.None
        );
        await controller.RemoveBans(
            new RemoveBansRequest { AgentAddresses = [agent.ToHex()] },
            CancellationToken.None
        );

        var result = Ok(
            await controller.AddBans(
                new AddBansRequest { AgentAddresses = [agent.ToHex()], Reason = "second" },
                CancellationToken.None
            )
        );

        Assert.Equal(1, result.Added);
        Assert.True(provider.Current.IsAgentBanned(agent));
        var row = Assert.Single(_repository.Rows);
        Assert.Equal("second", row.Reason);
        Assert.Null(row.RemovedAt);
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

    /// <summary>Keeps the rows the way <see cref="ArenaBanRepository"/> does.</summary>
    private sealed class InMemoryArenaBanRepository : IArenaBanRepository
    {
        public List<ArenaBan> Rows { get; } = new();

        public Task<List<ArenaBan>> GetActiveBansAsync(
            CancellationToken cancellationToken = default
        ) => Task.FromResult(Rows.Where(r => r.RemovedAt is null).ToList());

        public Task<ArenaBanChange> AddBansAsync(
            IReadOnlyCollection<Address> agentAddresses,
            IReadOnlyCollection<Address> avatarAddresses,
            string? reason,
            string? createdBy,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult(
                new ArenaBanChange(
                    Add(ArenaBanKind.AGENT, agentAddresses, reason, createdBy),
                    Add(ArenaBanKind.AVATAR, avatarAddresses, reason, createdBy)
                )
            );

        public Task<ArenaBanChange> RemoveBansAsync(
            IReadOnlyCollection<Address> agentAddresses,
            IReadOnlyCollection<Address> avatarAddresses,
            string? removedBy,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult(
                new ArenaBanChange(
                    Remove(ArenaBanKind.AGENT, agentAddresses, removedBy),
                    Remove(ArenaBanKind.AVATAR, avatarAddresses, removedBy)
                )
            );

        private List<Address> Add(
            ArenaBanKind kind,
            IEnumerable<Address> addresses,
            string? reason,
            string? createdBy
        )
        {
            var added = new List<Address>();
            foreach (var address in addresses.Distinct())
            {
                var row = Rows.SingleOrDefault(r => r.Kind == kind && r.Address == address);
                if (row is null)
                {
                    row = new ArenaBan { Id = Rows.Count + 1, Kind = kind, Address = address };
                    Rows.Add(row);
                }
                else if (row.RemovedAt is null)
                {
                    continue;
                }

                row.Reason = reason;
                row.CreatedBy = createdBy;
                row.CreatedAt = DateTime.UtcNow;
                row.RemovedAt = null;
                row.RemovedBy = null;
                added.Add(address);
            }

            return added;
        }

        private List<Address> Remove(
            ArenaBanKind kind,
            IEnumerable<Address> addresses,
            string? removedBy
        )
        {
            var removed = new List<Address>();
            foreach (var address in addresses.Distinct())
            {
                if (
                    Rows.SingleOrDefault(r =>
                        r.Kind == kind && r.Address == address && r.RemovedAt is null
                    )
                    is { } row
                )
                {
                    row.RemovedAt = DateTime.UtcNow;
                    row.RemovedBy = removedBy;
                    removed.Add(address);
                }
            }

            return removed;
        }
    }
}
