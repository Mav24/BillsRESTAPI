namespace BillsApi.Models;

/// <summary>
/// Represents a pending invitation to share a bill with another user.
/// </summary>
public class BillShareInvitation
{
    /// <summary>
    /// Unique identifier for the invitation record.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// The ID of the bill being shared.
    /// </summary>
    public int BillId { get; set; }

    /// <summary>
    /// The sender user ID.
    /// </summary>
    public required string FromUserId { get; set; }

    /// <summary>
    /// Recipient user ID.
    /// </summary>
    public required string ToUserId { get; set; }

    /// <summary>
    /// Recipient email at time of invitation.
    /// </summary>
    public required string ToEmail { get; set; }

    /// <summary>
    /// SHA-256 hash of the invitation token.
    /// </summary>
    public required string TokenHash { get; set; }

    /// <summary>
    /// Date/time the invitation was created.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Date/time the invitation expires.
    /// </summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// True if invitation was accepted.
    /// </summary>
    public bool Accepted { get; set; }

    /// <summary>
    /// True if invitation was declined.
    /// </summary>
    public bool Declined { get; set; }

    /// <summary>
    /// Date/time invitation was responded to.
    /// </summary>
    public DateTime? RespondedAt { get; set; }

    /// <summary>
    /// Navigation property for the bill.
    /// </summary>
    public Bill? Bill { get; set; }

    /// <summary>
    /// Navigation property for invitation sender.
    /// </summary>
    public User? FromUser { get; set; }

    /// <summary>
    /// Navigation property for invitation recipient.
    /// </summary>
    public User? ToUser { get; set; }
}
