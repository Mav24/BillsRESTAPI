namespace BillsApi.Models;

/// <summary>
/// Represents a recipient's request for the bill owner to confirm payment.
/// </summary>
public class BillPaymentApprovalRequest
{
    /// <summary>
    /// Unique identifier for this approval request.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Bill being marked as paid.
    /// </summary>
    public int BillId { get; set; }

    /// <summary>
    /// Bill owner user ID who must approve/reject.
    /// </summary>
    public required string OwnerUserId { get; set; }

    /// <summary>
    /// Recipient user ID requesting payment confirmation.
    /// </summary>
    public required string RequesterUserId { get; set; }

    /// <summary>
    /// Date/time the request was created.
    /// </summary>
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// True when owner approves this request.
    /// </summary>
    public bool Approved { get; set; }

    /// <summary>
    /// True when owner rejects this request.
    /// </summary>
    public bool Rejected { get; set; }

    /// <summary>
    /// Date/time owner responded.
    /// </summary>
    public DateTime? RespondedAt { get; set; }

    /// <summary>
    /// Navigation property for bill.
    /// </summary>
    public Bill? Bill { get; set; }

    /// <summary>
    /// Navigation property for bill owner.
    /// </summary>
    public User? OwnerUser { get; set; }

    /// <summary>
    /// Navigation property for requester.
    /// </summary>
    public User? RequesterUser { get; set; }
}
