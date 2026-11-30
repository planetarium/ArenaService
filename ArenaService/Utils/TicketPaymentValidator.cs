using System.Numerics;
using ArenaService.ActionValues;
using Libplanet.Crypto;
using Libplanet.Types.Assets;

namespace ArenaService.Utils;

public enum TicketPaymentValidationResult
{
    Valid,
    InvalidRecipient,
    InvalidCurrency,
    InsufficientPayment,
}

public static class TicketPaymentValidator
{
    /// <summary>
    /// Validates that a transfer action pays for a ticket purchase.
    /// </summary>
    /// <param name="transfer">The transfer_asset action found in the purchase tx.</param>
    /// <param name="recipientAddress">The ops address that must receive the payment.</param>
    /// <param name="goldCurrency">The planet's gold currency (NCG) read from chain state.</param>
    /// <param name="requiredAmount">The ticket price in major units of
    /// <paramref name="goldCurrency"/>.</param>
    public static TicketPaymentValidationResult Validate(
        TransferAssetsActionValue transfer,
        Address recipientAddress,
        Currency goldCurrency,
        decimal requiredAmount
    )
    {
        if (transfer.Recipient != recipientAddress)
        {
            return TicketPaymentValidationResult.InvalidRecipient;
        }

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
