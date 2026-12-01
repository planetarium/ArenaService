using System.Numerics;
using ArenaService.ActionValues;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.Utils;

public enum TicketPaymentValidationResult
{
    Valid,
    InvalidRecipient,
    InvalidSender,
    InvalidCurrency,
    InsufficientPayment,
}

public static class TicketPaymentValidator
{
    /// <summary>
    /// Validates that a transfer action pays for a ticket purchase.
    /// </summary>
    /// <param name="transfer">The transfer_asset action found in the purchase tx.</param>
    /// <param name="txSigner">The signer of the purchase tx.</param>
    /// <param name="purchaserAvatarAddress">The avatar that requested the purchase.</param>
    /// <param name="recipientAddress">The ops address that must receive the payment.</param>
    /// <param name="goldCurrency">The planet's gold currency (NCG) read from chain state.</param>
    /// <param name="requiredAmount">The ticket price in major units of
    /// <paramref name="goldCurrency"/>.</param>
    public static TicketPaymentValidationResult Validate(
        TransferAssetsActionValue transfer,
        Address txSigner,
        Address purchaserAvatarAddress,
        Address recipientAddress,
        Currency goldCurrency,
        decimal requiredAmount
    )
    {
        var payer = ValidatePayer(transfer, txSigner, purchaserAvatarAddress, recipientAddress);
        return payer == TicketPaymentValidationResult.Valid
            ? ValidatePayment(transfer, goldCurrency, requiredAmount)
            : payer;
    }

    /// <summary>
    /// Checks that the transfer goes to the ops address and was made by the agent that owns
    /// the purchasing avatar. Returns <see cref="TicketPaymentValidationResult.Valid"/>,
    /// <see cref="TicketPaymentValidationResult.InvalidRecipient"/> or
    /// <see cref="TicketPaymentValidationResult.InvalidSender"/>.
    /// </summary>
    public static TicketPaymentValidationResult ValidatePayer(
        TransferAssetsActionValue transfer,
        Address txSigner,
        Address purchaserAvatarAddress,
        Address recipientAddress
    )
    {
        if (transfer.Recipient != recipientAddress)
        {
            return TicketPaymentValidationResult.InvalidRecipient;
        }

        // The payment must come from the agent that owns the purchasing avatar, so a tx id
        // signed by someone else cannot be redeemed for this avatar.
        if (
            transfer.Sender != txSigner
            || !AvatarAddressValidator.CheckSignerContainsAvatar(txSigner, purchaserAvatarAddress)
        )
        {
            return TicketPaymentValidationResult.InvalidSender;
        }

        return TicketPaymentValidationResult.Valid;
    }

    /// <summary>
    /// Checks that the transfer pays exactly <paramref name="requiredAmount"/> in
    /// <paramref name="goldCurrency"/>. Returns <see cref="TicketPaymentValidationResult.Valid"/>,
    /// <see cref="TicketPaymentValidationResult.InvalidCurrency"/> or
    /// <see cref="TicketPaymentValidationResult.InsufficientPayment"/>.
    /// </summary>
    public static TicketPaymentValidationResult ValidatePayment(
        TransferAssetsActionValue transfer,
        Currency goldCurrency,
        decimal requiredAmount
    )
    {
        // Currency equality compares ticker, decimal places, minters and supply settings,
        // so a different currency that reuses the "NCG" ticker is rejected as well.
        if (!transfer.Amount.Currency.Equals(goldCurrency))
        {
            return TicketPaymentValidationResult.InvalidCurrency;
        }

        if (!TryToRawValue(requiredAmount, goldCurrency.DecimalPlaces, out var requiredRaw))
        {
            return TicketPaymentValidationResult.InsufficientPayment;
        }

        return transfer.Amount.RawValue == requiredRaw
            ? TicketPaymentValidationResult.Valid
            : TicketPaymentValidationResult.InsufficientPayment;
    }

    private static bool TryToRawValue(decimal amount, byte decimalPlaces, out BigInteger rawValue)
    {
        rawValue = BigInteger.Zero;
        try
        {
            var scaled = amount;
            for (var i = 0; i < decimalPlaces; i++)
            {
                scaled = checked(scaled * 10m);
            }

            if (scaled != decimal.Truncate(scaled))
            {
                return false;
            }

            rawValue = new BigInteger(scaled);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}
