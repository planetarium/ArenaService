using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Libplanet.Types.Tx;

namespace ArenaService.Shared.Models;

/// <summary>
/// A payment tx that has settled a ticket purchase. The tx id is the primary key, so a tx
/// settles at most one battle or refresh ticket purchase. A row is inserted, in the same DB
/// transaction that writes the purchase's outcome, once the tx is known to be a payment by the
/// purchaser to the ops address: whether it bought tickets (<see cref="Outcome"/> SUCCESS) or
/// was rejected for its currency, amount or the purchase limit. A claim by anyone else, or
/// one still in flight, never reserves a tx.
/// </summary>
[Table("used_ticket_purchase_txs")]
public class UsedTicketPurchaseTx
{
    [Key]
    public TxId TxId { get; set; }

    [Required]
    public TicketPurchaseType TicketType { get; set; }

    /// <summary>
    /// Id of the <see cref="BattleTicket.BattleTicketPurchaseLog"/> or
    /// <see cref="RefreshTicket.RefreshTicketPurchaseLog"/> that redeemed the tx, depending on
    /// <see cref="TicketType"/>.
    /// </summary>
    [Required]
    public int PurchaseLogId { get; set; }

    [Required]
    [StringLength(40, MinimumLength = 40)]
    public Address AvatarAddress { get; set; }

    /// <summary>
    /// How the purchase that used the tx ended: SUCCESS, INSUFFICIENT_PAYMENT or
    /// NO_REMAINING_PURCHASE_COUNT, or DUPLICATE_TRANSACTION for a failed log from before
    /// this table that the back office reserved the tx for when reviewing it. Only a
    /// purchase that did not succeed may be refunded.
    /// </summary>
    [Required]
    public PurchaseStatus Outcome { get; set; } = PurchaseStatus.SUCCESS;

    [Required]
    [Column(TypeName = "timestamptz")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
