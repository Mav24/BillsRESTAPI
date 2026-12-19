namespace BillsWeb.Models;

public class BillShareInvitationViewModel
{
    public string Id { get; set; } = string.Empty;
    public int BillId { get; set; }
    public string BillName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string FromUserId { get; set; } = string.Empty;
    public string FromUsername { get; set; } = string.Empty;
    public string ToEmail { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
