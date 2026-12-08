using ArenaService;
using ArenaService.Shared.Data;
using SentryOptions = ArenaService.Options.SentryOptions;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseSentry(o =>
{
    var sentrySection = builder.Configuration.GetSection(SentryOptions.SectionName);
    var sentryOptions = sentrySection.Get<SentryOptions>();

    if (sentryOptions != null && sentryOptions.Enabled && !string.IsNullOrEmpty(sentryOptions.Dsn))
    {
        o.Dsn = sentryOptions.Dsn;
        o.Debug = sentryOptions.Debug;

        if (!string.IsNullOrEmpty(sentryOptions.Environment))
        {
            o.Environment = sentryOptions.Environment;
        }
    }
});

var startup = new Startup(builder.Configuration);
startup.ConfigureServices(builder.Services);

var app = builder.Build();

// Apply pending migrations before any hosted service touches the database. Only this API process does it;
// the back office shares the database and never migrates. Turn off with Database__MigrateOnStartup=false.
if (builder.Configuration.GetValue(
        $"{DatabaseMigrator.SectionName}:{DatabaseMigrator.MigrateOnStartupKey}", true))
{
    using var scope = app.Services.CreateScope();
    await DatabaseMigrator.MigrateAsync(
        scope.ServiceProvider.GetRequiredService<ArenaDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseMigrator")
    );
}

var env = app.Services.GetRequiredService<IWebHostEnvironment>();
startup.Configure(app, env, app.Services);

app.Run();
