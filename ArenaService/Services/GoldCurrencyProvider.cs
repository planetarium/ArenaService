using ArenaService.Client;
using System.Runtime.CompilerServices;
using Bencodex;
using Bencodex.Types;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.Services;

public interface IGoldCurrencyProvider
{
    /// <summary>
    /// Returns the planet's gold currency (NCG) as recorded in chain state.
    /// </summary>
    Task<Currency> GetGoldCurrencyAsync();
}

/// <summary>
/// Reads <c>GoldCurrencyState</c> from the connected headless node once and caches it.
/// The gold currency differs per planet (e.g. its minters), so it must come from the chain
/// rather than being matched by ticker. A failed read is not cached, so the next call
/// tries again.
/// </summary>
public class GoldCurrencyProvider : IGoldCurrencyProvider
{
    // ReservedAddresses.LegacyAccount
    public static readonly Address LegacyAccountAddress = new(
        "1000000000000000000000000000000000000000"
    );

    // Nekoyume.Addresses.GoldCurrency
    public static readonly Address GoldCurrencyStateAddress = new(
        "000000000000000000000000000000000000000a"
    );

    private static readonly Codec Codec = new();

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Currency is a struct, so a Currency? field could be read torn by the lock-free fast
    // path. A reference to an immutable box is published atomically instead.
    private volatile StrongBox<Currency>? _cached;

    public GoldCurrencyProvider(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<Currency> GetGoldCurrencyAsync()
    {
        if (_cached is { } cached)
        {
            return cached.Value;
        }

        await _lock.WaitAsync();
        try
        {
            if (_cached is { } cachedAfterWait)
            {
                return cachedAfterWait.Value;
            }

            using var scope = _scopeFactory.CreateScope();
            var client = scope.ServiceProvider.GetRequiredService<IHeadlessClient>();
            var response = await client.GetState.ExecuteAsync(
                LegacyAccountAddress.ToHex().ToLower(),
                GoldCurrencyStateAddress.ToHex().ToLower()
            );

            if (response.Data?.State is null)
            {
                throw new InvalidOperationException("Gold currency state was not found.");
            }

            var currency = ParseGoldCurrencyState(
                Codec.Decode(Convert.FromHexString(response.Data.State))
            );
            _cached = new StrongBox<Currency>(currency);
            return currency;
        }
        finally
        {
            _lock.Release();
        }
    }

    public static Currency ParseGoldCurrencyState(IValue state)
    {
        if (state is Dictionary dict && dict.TryGetValue((Text)"currency", out var currency))
        {
            return new Currency(currency);
        }

        throw new InvalidOperationException("Invalid gold currency state.");
    }
}
