using ArenaService.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Moq;

namespace ArenaService.Tests.Utils;

public class ApiExposureTests
{
    private static IHostEnvironment Env(string name)
    {
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns(name);
        return env.Object;
    }

    private static IConfiguration Config(string? swaggerEnabled) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                swaggerEnabled is null
                    ? new Dictionary<string, string?>()
                    : new Dictionary<string, string?> { ["Swagger:Enabled"] = swaggerEnabled }
            )
            .Build();

    [Fact]
    public void Swagger_IsOffInProductionByDefault()
    {
        Assert.False(ApiExposure.IsSwaggerEnabled(Env(Environments.Production), Config(null)));
    }

    [Fact]
    public void Swagger_CanBeTurnedOnInProduction()
    {
        Assert.True(ApiExposure.IsSwaggerEnabled(Env(Environments.Production), Config("true")));
    }

    [Fact]
    public void Swagger_IsOnInDevelopment()
    {
        Assert.True(ApiExposure.IsSwaggerEnabled(Env(Environments.Development), Config(null)));
    }
}
