namespace ArenaService.Shared.Models.Enums;

/// <summary>The result of marking a ticket purchase as reviewed.</summary>
public enum TicketPurchaseReviewResult
{
    /// <summary>The purchase is marked as reviewed.</summary>
    Reviewed,

    /// <summary>No purchase log has that id.</summary>
    NotFound,

    /// <summary>The purchase's tx bought tickets, so there is nothing to refund.</summary>
    TxBoughtTickets,

    /// <summary>
    /// The purchase's tx is recorded as settling another purchase, which is the one to
    /// review; refunding this one too would refund the payment twice.
    /// </summary>
    TxSettledByAnotherPurchase,
}
