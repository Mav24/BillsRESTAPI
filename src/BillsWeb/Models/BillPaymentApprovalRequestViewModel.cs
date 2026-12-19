namespace BillsWeb.Models;

public class BillPaymentApprovalRequestViewModel
{
    public string Id { get; set; } = string.Empty;
    public int BillId { get; set; }
    public string BillName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime Date { get; set; }
    public string RequesterUserId { get; set; } = string.Empty;
    public string RequesterUsername { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
}

public class MyPendingPaymentApprovalRequestViewModel
{
    public string Id { get; set; } = string.Empty;
    public int BillId { get; set; }
    public string BillName { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
}
