using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;
using Libplanet.Types.Tx;

namespace ArenaService.Shared.Models;

/// <summary>
/// A payment tx that has bought tickets. The tx id is the primary key, so a tx can buy
/// battle or refresh tickets at most once. A row is inserted in the same DB transaction
/// that grants the tickets, and only after the payment was validated, so a claim that is
/// still in flight or was rejected never reserves a tx.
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

    [Required]
    [Column(TypeName = "timestamptz")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
