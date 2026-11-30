using ArenaService.Shared.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ArenaService.IntegrationTests.Fixtures;

/// <summary>
/// Creates PostgreSQL databases for tests that need the real schema.
/// <para>
/// The server comes from the <c>ARENA_TEST_POSTGRES</c> environment variable, an Npgsql
/// connection string whose user can create databases. It defaults to
/// <c>Host=localhost;Port=5432;Username=postgres;Password=postgres</c>.
/// </para>
/// <para>
/// All migrations are applied once to a template database, and every test gets its own copy
/// of it, so tests do not share rows. All databases are dropped on dispose.
/// </para>
/// </summary>
public class PostgresTestFixture : IAsyncLifetime
{
    public const string ConnectionStringVariable = "ARENA_TEST_POSTGRES";

    private const string DefaultConnectionString =
        "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private readonly string _serverConnectionString;
    private readonly string _templateName = $"arena_test_template_{Guid.NewGuid():N}";
    private readonly List<string> _databases = new();

    public PostgresTestFixture()
    {
        var builder = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(ConnectionStringVariable)
                ?? DefaultConnectionString
        )
        {
            Database = "postgres",
            Pooling = false,
        };
        _serverConnectionString = builder.ConnectionString;
    }

    public async Task InitializeAsync()
    {
        await ExecuteOnServerAsync($"CREATE DATABASE \"{_templateName}\"");

        var options = CreateOptions(ConnectionStringFor(_templateName, pooling: false));
        await using var context = CreateContext(options);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var database in _databases.Append(_templateName))
        {
            await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        }
    }

    /// <summary>
    /// Creates an empty, fully migrated database and returns its connection string.
    /// </summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"arena_test_{Guid.NewGuid():N}";
        lock (_databases)
        {
            _databases.Add(name);
        }

        await ExecuteOnServerAsync($"CREATE DATABASE \"{name}\" TEMPLATE \"{_templateName}\"");
        return ConnectionStringFor(name, pooling: true);
    }

    /// <summary>
    /// Creates a database with no migrations applied and returns its connection string.
    /// </summary>
    public async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = $"arena_test_{Guid.NewGuid():N}";
        lock (_databases)
        {
            _databases.Add(name);
        }

        await ExecuteOnServerAsync($"CREATE DATABASE \"{name}\"");
        return ConnectionStringFor(name, pooling: true);
    }

    public static DbContextOptions<ArenaDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<ArenaDbContext>()
            .UseNpgsql(
                connectionString,
                npgsqlOptions => npgsqlOptions.MigrationsAssembly("ArenaService.Shared")
            )
            .UseSnakeCaseNamingConvention()
            .Options;

    /// <summary>
    /// Creates a context the way dependency injection does. Its DbSet properties are
    /// <c>required</c>, and an object initializer would overwrite the sets EF assigns in the
    /// constructor, so the constructor is invoked through reflection.
    /// </summary>
    public static ArenaDbContext CreateContext(DbContextOptions<ArenaDbContext> options) =>
        (ArenaDbContext)Activator.CreateInstance(typeof(ArenaDbContext), options)!;

    private string ConnectionStringFor(string database, bool pooling) =>
        new NpgsqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = database,
            Pooling = pooling,
        }.ConnectionString;

    private async Task ExecuteOnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_serverConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition(Name)]
public class PostgresCollection : ICollectionFixture<PostgresTestFixture>
{
    public const string Name = "Postgres";
}
