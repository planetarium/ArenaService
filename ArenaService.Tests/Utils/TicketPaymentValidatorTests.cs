using ArenaService.ActionValues;
using ArenaService.Services;
using ArenaService.Shared.Extensions;
using ArenaService.Utils;
using Bencodex;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.Tests.Utils;

#pragma warning disable CS0618 // Currency.Legacy is how lib9c defines NCG and Mead.
public class TicketPaymentValidatorTests
{
    // GoldCurrencyState read from the odin and heimdall chains (same on internal and mainnet).
    private const string OdinGoldCurrencyStateHex =
        "6475373a6164647265737332303a000000000000000000000000000000000000000a75383a63757272656e6379647531333a646563696d616c506c61636573313a0275373a6d696e746572736c32303a47d082a115c63e7b58b1532d20e631538eafadde6575363a7469636b657275333a4e43476565";
    private const string HeimdallGoldCurrencyStateHex =
        "6475373a6164647265737332303a000000000000000000000000000000000000000a75383a63757272656e6379647531333a646563696d616c506c61636573313a0275373a6d696e746572736e75363a7469636b657275333a4e4347657531333a696e697469616c537570706c7969306565";

    private static readonly Address OdinNcgMinter = new(
        "47d082a115c63e7b58b1532d20e631538eafadde"
    );
    private static readonly Currency OdinNcg = Currency.Legacy("NCG", 2, OdinNcgMinter);
    private static readonly Currency HeimdallNcg = Currency.Legacy("NCG", 2, null);
    private static readonly Currency Mead = Currency.Legacy("Mead", 18, null);

    private static readonly Address Recipient = new(
        "6EC1Fd2c95C409747CAE6F836182666F8EC31C9C"
    );

    private readonly Address _agent = new PrivateKey().Address;
    private readonly Address _avatar;

    public TicketPaymentValidatorTests()
    {
        _avatar = _agent.Derive("avatar-state-1");
    }

    private TransferAssetsActionValue Transfer(
        FungibleAssetValue amount,
        Address? sender = null,
        Address? recipient = null
    ) =>
        new()
        {
            Sender = sender ?? _agent,
            Recipient = recipient ?? Recipient,
            Amount = amount,
        };

    private TicketPaymentValidationResult Validate(
        TransferAssetsActionValue transfer,
        Currency goldCurrency,
        decimal requiredAmount,
        Address? signer = null,
        Address? avatar = null
    ) =>
        TicketPaymentValidator.Validate(
            transfer,
            signer ?? _agent,
            avatar ?? _avatar,
            Recipient,
            goldCurrency,
            requiredAmount
        );

    [Theory]
    [InlineData("1", 1.0)]
    [InlineData("2.2", 2.2)]
    [InlineData("5.20", 5.2)]
    public void Accepts_ExactGoldPayment(string paid, double required)
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, paid));

        Assert.Equal(
            TicketPaymentValidationResult.Valid,
            Validate(transfer, OdinNcg, (decimal)required)
        );
    }

    [Fact]
    public void Accepts_RequiredAmountWithExtraScale()
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, "2.2"));

        Assert.Equal(TicketPaymentValidationResult.Valid, Validate(transfer, OdinNcg, 2.2000m));
    }

    [Fact]
    public void Rejects_OtherCurrency()
    {
        var transfer = Transfer(new FungibleAssetValue(Mead, 0, 1));

        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, OdinNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_OtherCurrencyEvenIfQuantityMatches()
    {
        var transfer = Transfer(FungibleAssetValue.Parse(Mead, "1"));

        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, OdinNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_NcgTickerWithOtherMinters()
    {
        var fakeNcg = Currency.Legacy("NCG", 2, new PrivateKey().Address);
        var transfer = Transfer(FungibleAssetValue.Parse(fakeNcg, "1"));

        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, OdinNcg, 1m)
        );
        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, HeimdallNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_NcgTickerWithOtherDecimalPlaces()
    {
        var fakeNcg = Currency.Legacy("NCG", 18, null);
        var transfer = Transfer(FungibleAssetValue.Parse(fakeNcg, "1"));

        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, HeimdallNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_OtherPlanetsNcg()
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, "1"));

        Assert.Equal(
            TicketPaymentValidationResult.InvalidCurrency,
            Validate(transfer, HeimdallNcg, 1m)
        );
    }

    [Theory]
    [InlineData("0.99")]
    [InlineData("1.01")]
    [InlineData("100")]
    public void Rejects_WrongAmount(string paid)
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, paid));

        Assert.Equal(
            TicketPaymentValidationResult.InsufficientPayment,
            Validate(transfer, OdinNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_RequiredAmountFinerThanCurrency()
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, "1.23"));

        Assert.Equal(
            TicketPaymentValidationResult.InsufficientPayment,
            Validate(transfer, OdinNcg, 1.234m)
        );
    }

    [Fact]
    public void Rejects_WrongRecipient()
    {
        var transfer = Transfer(
            FungibleAssetValue.Parse(OdinNcg, "1"),
            recipient: new PrivateKey().Address
        );

        Assert.Equal(
            TicketPaymentValidationResult.InvalidRecipient,
            Validate(transfer, OdinNcg, 1m)
        );
    }

    [Fact]
    public void Rejects_TxSignedByAnotherAgent()
    {
        // Someone else's valid payment tx must not buy tickets for this avatar.
        var otherAgent = new PrivateKey().Address;
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, "1"), sender: otherAgent);

        Assert.Equal(
            TicketPaymentValidationResult.InvalidSender,
            Validate(transfer, OdinNcg, 1m, signer: otherAgent)
        );
    }

    [Fact]
    public void Rejects_TransferSenderDifferentFromSigner()
    {
        var transfer = Transfer(
            FungibleAssetValue.Parse(OdinNcg, "1"),
            sender: new PrivateKey().Address
        );

        Assert.Equal(
            TicketPaymentValidationResult.InvalidSender,
            Validate(transfer, OdinNcg, 1m)
        );
    }

    [Fact]
    public void Accepts_AnyAvatarSlotOfSigner()
    {
        var transfer = Transfer(FungibleAssetValue.Parse(OdinNcg, "1"));

        foreach (var slot in new[] { 0, 1, 2 })
        {
            Assert.Equal(
                TicketPaymentValidationResult.Valid,
                Validate(transfer, OdinNcg, 1m, avatar: _agent.Derive($"avatar-state-{slot}"))
            );
        }
    }

    [Fact]
    public void ParsesGoldCurrencyStateOfEachPlanet()
    {
        var codec = new Codec();

        var odin = GoldCurrencyProvider.ParseGoldCurrencyState(
            codec.Decode(Convert.FromHexString(OdinGoldCurrencyStateHex))
        );
        var heimdall = GoldCurrencyProvider.ParseGoldCurrencyState(
            codec.Decode(Convert.FromHexString(HeimdallGoldCurrencyStateHex))
        );

        Assert.Equal(OdinNcg, odin);
        Assert.Equal(HeimdallNcg, heimdall);
        Assert.NotEqual(odin, heimdall);
    }
}
#pragma warning restore CS0618
