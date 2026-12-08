using ArenaService.IntegrationTests.Fixtures;
using ArenaService.Shared.Data;
using ArenaService.Shared.Models.Enums;
using ArenaService.Shared.Repositories;
using Libplanet.Crypto;
using Microsoft.EntityFrameworkCore;

namespace ArenaService.IntegrationTests.Bans;

/// <summary>The <c>arena_bans</c> table and its SQL, on the migrated PostgreSQL schema.</summary>
[Collection(PostgresCollection.Name)]
public class ArenaBanRepositoryTests
{
    private readonly PostgresTestFixture _fixture;

    public ArenaBanRepositoryTests(PostgresTestFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task<DbContextOptions<ArenaDbContext>> NewDatabaseAsync() =>
        PostgresTestFixture.CreateOptions(await _fixture.CreateDatabaseAsync());

    private static async Task<T> WithRepositoryAsync<T>(
        DbContextOptions<ArenaDbContext> options,
        Func<ArenaBanRepository, Task<T>> action
    )
    {
        await using var context = PostgresTestFixture.CreateContext(options);
        return await action(new ArenaBanRepository(context));
    }

    [Fact]
    public async Task AddBans_BansOnce_AndSkipsWhatIsBannedAlready()
    {
        var options = await NewDatabaseAsync();
        var agent = new PrivateKey().Address;
        var avatar = new PrivateKey().Address;

        var first = await WithRepositoryAsync(
            options,
            r => r.AddBansAsync([agent, agent], [avatar, agent], "bot accounts", "ops")
        );
        var second = await WithRepositoryAsync(
            options,
            r => r.AddBansAsync([agent], [avatar], "other", "someone")
        );

        Assert.Equal([agent], first.Agents);
        // The same address can be banned as an agent and as an avatar.
        Assert.Equal([avatar, agent], first.Avatars.OrderBy(a => a == agent));
        Assert.Equal(0, second.Count);

        var bans = await WithRepositoryAsync(options, r => r.GetActiveBansAsync());
        Assert.Equal(3, bans.Count);
        var agentBan = Assert.Single(bans, b => b.Kind == ArenaBanKind.AGENT);
        Assert.Equal(agent, agentBan.Address);
        // An address that was banned already keeps its first reason.
        Assert.Equal("bot accounts", agentBan.Reason);
        Assert.Equal("ops", agentBan.CreatedBy);
        Assert.Null(agentBan.RemovedAt);
    }

    [Fact]
    public async Task Addresses_AreStoredLikeTheOtherAddressColumns()
    {
        var options = await NewDatabaseAsync();
        var agent = new PrivateKey().Address;
        await WithRepositoryAsync(options, r => r.AddBansAsync([agent], [], null, null));

        await using var context = PostgresTestFixture.CreateContext(options);
        var stored = await context
            .Database.SqlQueryRaw<string>("SELECT address AS \"Value\" FROM arena_bans")
            .SingleAsync();
        Assert.Equal(agent.ToHex().ToLower(), stored);
        Assert.Equal(agent, (await context.ArenaBans.SingleAsync()).Address);
    }

    [Fact]
    public async Task RemoveBans_KeepsTheRows_AndABanCanBeAddedAgain()
    {
        var options = await NewDatabaseAsync();
        var agent = new PrivateKey().Address;
        var stillBanned = new PrivateKey().Address;
        await WithRepositoryAsync(
            options,
            r => r.AddBansAsync([agent, stillBanned], [], "first", "ops")
        );

        var removed = await WithRepositoryAsync(
            options,
            r => r.RemoveBansAsync([agent, new PrivateKey().Address], [agent], "lead")
        );
        var removedAgain = await WithRepositoryAsync(
            options,
            r => r.RemoveBansAsync([agent], [], "lead")
        );

        Assert.Equal([agent], removed.Agents);
        Assert.Empty(removed.Avatars);
        Assert.Equal(0, removedAgain.Count);
        Assert.Equal(
            [stillBanned],
            (await WithRepositoryAsync(options, r => r.GetActiveBansAsync())).Select(b => b.Address)
        );

        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            var row = await context.ArenaBans.SingleAsync(b => b.Address == agent);
            Assert.NotNull(row.RemovedAt);
            Assert.Equal("lead", row.RemovedBy);
            Assert.Equal("first", row.Reason);
        }

        var readded = await WithRepositoryAsync(
            options,
            r => r.AddBansAsync([agent], [], "second", "ops2")
        );
        Assert.Equal([agent], readded.Agents);
        await using (var context = PostgresTestFixture.CreateContext(options))
        {
            var row = await context.ArenaBans.SingleAsync(b => b.Address == agent);
            Assert.Null(row.RemovedAt);
            Assert.Null(row.RemovedBy);
            Assert.Equal("second", row.Reason);
            Assert.Equal("ops2", row.CreatedBy);
            Assert.Equal(2, await context.ArenaBans.CountAsync());
        }
    }

    [Fact]
    public async Task AddBans_TakesThousandsOfAddresses()
    {
        var options = await NewDatabaseAsync();
        var agents = Enumerable.Range(0, 5_000).Select(_ => new PrivateKey().Address).ToList();

        var added = await WithRepositoryAsync(options, r => r.AddBansAsync(agents, [], null, null));
        var again = await WithRepositoryAsync(options, r => r.AddBansAsync(agents, [], null, null));

        Assert.Equal(5_000, added.Agents.Count);
        Assert.Equal(0, again.Count);
        Assert.Equal(
            5_000,
            (await WithRepositoryAsync(options, r => r.GetActiveBansAsync())).Count
        );
    }

    [Fact]
    public async Task ConcurrentAdds_OfTheSameAddresses_BanEachOnce()
    {
        var options = await NewDatabaseAsync();
        var agents = Enumerable.Range(0, 200).Select(_ => new PrivateKey().Address).ToList();

        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(_ =>
                    WithRepositoryAsync(options, r => r.AddBansAsync(agents, [], null, null))
                )
        );

        Assert.Equal(200, results.Sum(r => r.Agents.Count));
        Assert.Equal(
            200,
            (await WithRepositoryAsync(options, r => r.GetActiveBansAsync())).Count
        );
    }
}
