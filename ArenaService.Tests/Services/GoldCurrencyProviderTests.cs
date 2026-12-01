using ArenaService.Client;
using ArenaService.Services;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StrawberryShake;

namespace ArenaService.Tests.Services;

#pragma warning disable CS0618 // Currency.Legacy is how lib9c defines NCG.
public class GoldCurrencyProviderTests
{
    // GoldCurrencyState read from the odin chain.
    private const string OdinGoldCurrencyStateHex =
        "6475373a6164647265737332303a000000000000000000000000000000000000000a75383a63757272656e6379647531333a646563696d616c506c61636573313a0275373a6d696e746572736c32303a47d082a115c63e7b58b1532d20e631538eafadde6575363a7469636b657275333a4e43476565";

    private static readonly Currency OdinNcg = Currency.Legacy(
        "NCG",
        2,
        new Address("47d082a115c63e7b58b1532d20e631538eafadde")
    );

    private readonly Mock<IGetStateQuery> _getState = new();

    private GoldCurrencyProvider CreateProvider()
    {
        var client = new Mock<IHeadlessClient>();
        client.SetupGet(c => c.GetState).Returns(_getState.Object);

        var services = new ServiceCollection();
        services.AddScoped(_ => client.Object);
        return new GoldCurrencyProvider(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()
        );
    }

    private static IOperationResult<IGetStateResult> StateResult(string? stateHex)
    {
        var data = new Mock<IGetStateResult>();
        data.SetupGet(d => d.State).Returns(stateHex);
        var result = new Mock<IOperationResult<IGetStateResult>>();
        result.SetupGet(r => r.Data).Returns(data.Object);
        return result.Object;
    }

    [Fact]
    public async Task ReadsTheStateOnceForConcurrentCallers()
    {
        var release = new TaskCompletionSource<IOperationResult<IGetStateResult>>();
        _getState
            .Setup(q => q.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), default))
            .Returns(release.Task);
        var provider = CreateProvider();

        var calls = Enumerable.Range(0, 16).Select(_ => provider.GetGoldCurrencyAsync()).ToList();
        release.SetResult(StateResult(OdinGoldCurrencyStateHex));
        var currencies = await Task.WhenAll(calls);

        Assert.All(currencies, c => Assert.Equal(OdinNcg, c));
        Assert.Equal(OdinNcg, await provider.GetGoldCurrencyAsync());
        _getState.Verify(
            q => q.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), default),
            Times.Once
        );
    }

    [Fact]
    public async Task DoesNotCacheAFailedRead()
    {
        _getState
            .SetupSequence(q => q.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), default))
            .ReturnsAsync(StateResult(null))
            .ThrowsAsync(new HttpRequestException("headless is down"))
            .ReturnsAsync(StateResult(OdinGoldCurrencyStateHex));
        var provider = CreateProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(provider.GetGoldCurrencyAsync);
        await Assert.ThrowsAsync<HttpRequestException>(provider.GetGoldCurrencyAsync);
        Assert.Equal(OdinNcg, await provider.GetGoldCurrencyAsync());
        Assert.Equal(OdinNcg, await provider.GetGoldCurrencyAsync());
        _getState.Verify(
            q => q.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), default),
            Times.Exactly(3)
        );
    }
}
#pragma warning restore CS0618
