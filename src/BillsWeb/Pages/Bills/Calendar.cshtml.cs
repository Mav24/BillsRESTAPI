using BillsWeb.Models;
using BillsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BillsWeb.Pages.Bills;

public class BillsCalendarModel : PageModel
{
    private readonly IBillsApiClient _apiClient;

    public Dictionary<int, List<BillViewModel>> BillsByDay { get; set; } = new();
    public List<BillShareInvitationViewModel> PendingInvitations { get; set; } = new();
    public List<BillPaymentApprovalRequestViewModel> PendingOwnerPaymentRequests { get; set; } = new();
    public List<MyPendingPaymentApprovalRequestViewModel> MyPendingPaymentRequests { get; set; } = new();
    public HashSet<int> MyPendingPaymentRequestBillIds { get; set; } = new();
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthName { get; set; } = string.Empty;
    public int DaysInMonth { get; set; }
    public int FirstDayOffset { get; set; }
    public string? IncomingShareToken { get; set; }

    [TempData]
    public string? Message { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    // Monthly summary totals
    public decimal MonthFullTotal { get; set; }
    public decimal MonthMyShare { get; set; }
    public decimal MonthTheyOwe { get; set; }
    public decimal MonthPaidTotal { get; set; }
    public int MonthUnpaidCount { get; set; }

    public BillsCalendarModel(IBillsApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    public async Task<IActionResult> OnGetAsync(int? year, int? month, string? shareToken)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            if (!string.IsNullOrWhiteSpace(shareToken))
            {
                var returnUrl = Url.Page("/Bills/Calendar", values: new { year, month, shareToken });
                return RedirectToPage("/Auth/Login", new { returnUrl });
            }

            return RedirectToPage("/Auth/Login");
        }

        var today = DateTime.Today;
        Year = year ?? today.Year;
        Month = month ?? today.Month;
        IncomingShareToken = shareToken;

        // Clamp to valid range
        if (Month < 1) Month = 1;
        if (Month > 12) Month = 12;

        var firstOfMonth = new DateTime(Year, Month, 1);
        MonthName = firstOfMonth.ToString("MMMM yyyy");
        DaysInMonth = DateTime.DaysInMonth(Year, Month);
        FirstDayOffset = (int)firstOfMonth.DayOfWeek; // 0=Sunday

        var allBills = await _apiClient.GetBillsAsync(token);
        PendingInvitations = await _apiClient.GetPendingBillShareInvitationsAsync(token);
        PendingOwnerPaymentRequests = await _apiClient.GetPendingOwnerPaymentApprovalRequestsAsync(token);
        MyPendingPaymentRequests = await _apiClient.GetMyPendingPaymentApprovalRequestsAsync(token);
        MyPendingPaymentRequestBillIds = MyPendingPaymentRequests.Select(r => r.BillId).ToHashSet();

        var monthBills = allBills
            .Where(b => b.Date.Year == Year && b.Date.Month == Month)
            .ToList();

        BillsByDay = monthBills
            .GroupBy(b => b.Date.Day)
            .ToDictionary(g => g.Key, g => g.ToList());

        MonthFullTotal   = monthBills.Sum(b => b.Amount);
        MonthPaidTotal   = monthBills.Where(b => b.IsPaid).Sum(b => b.Amount);
        MonthTheyOwe     = monthBills.Where(b => !b.IsPaid).Sum(b => b.AmountOverMinimum);
        MonthMyShare     = monthBills.Where(b => !b.IsPaid).Sum(b => b.Amount - b.AmountOverMinimum);
        MonthUnpaidCount = monthBills.Count(b => !b.IsPaid);

        return Page();
    }

    public async Task<IActionResult> OnPostAcceptInvitationTokenAsync(string shareToken, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            var returnUrl = Url.Page("/Bills/Calendar", values: new { year, month, shareToken });
            return RedirectToPage("/Auth/Login", new { returnUrl });
        }

        if (string.IsNullOrWhiteSpace(shareToken))
        {
            ErrorMessage = "Invalid invitation token.";
            return RedirectToPage(new { year, month });
        }

        var (success, errorMessage) = await _apiClient.AcceptBillShareInvitationByTokenAsync(shareToken, token);
        if (success)
        {
            Message = "Bill share invitation accepted.";
        }
        else
        {
            ErrorMessage = errorMessage ?? "Failed to accept invitation token.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostDeclineInvitationTokenAsync(string shareToken, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            var returnUrl = Url.Page("/Bills/Calendar", values: new { year, month, shareToken });
            return RedirectToPage("/Auth/Login", new { returnUrl });
        }

        if (string.IsNullOrWhiteSpace(shareToken))
        {
            ErrorMessage = "Invalid invitation token.";
            return RedirectToPage(new { year, month });
        }

        var (success, errorMessage) = await _apiClient.DeclineBillShareInvitationByTokenAsync(shareToken, token);
        if (success)
        {
            Message = "Bill share invitation declined.";
        }
        else
        {
            ErrorMessage = errorMessage ?? "Failed to decline invitation token.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostAcceptInvitationAsync(string invitationId, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        if (string.IsNullOrWhiteSpace(invitationId))
        {
            ErrorMessage = "Invalid invitation";
            return RedirectToPage(new { year, month });
        }

        var success = await _apiClient.AcceptBillShareInvitationAsync(invitationId, token);
        if (success)
        {
            Message = "Bill share invitation accepted.";
        }
        else
        {
            ErrorMessage = "Failed to accept invitation.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostDeclineInvitationAsync(string invitationId, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        if (string.IsNullOrWhiteSpace(invitationId))
        {
            ErrorMessage = "Invalid invitation";
            return RedirectToPage(new { year, month });
        }

        var success = await _apiClient.DeclineBillShareInvitationAsync(invitationId, token);
        if (success)
        {
            Message = "Bill share invitation declined.";
        }
        else
        {
            ErrorMessage = "Failed to decline invitation.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int? id)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        await _apiClient.DeleteBillAsync(id ?? 0, token);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRequestPaymentApprovalAsync(int billId, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        var (success, errorMessage) = await _apiClient.RequestBillPaymentApprovalAsync(billId, token);
        if (success)
        {
            Message = "Payment approval request sent to bill owner.";
        }
        else
        {
            ErrorMessage = errorMessage ?? "Failed to request payment approval.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostApprovePaymentRequestAsync(string requestId, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        var (success, errorMessage) = await _apiClient.ApproveBillPaymentRequestAsync(requestId, token);
        if (success)
        {
            Message = "Payment request approved and bill marked paid.";
        }
        else
        {
            ErrorMessage = errorMessage ?? "Failed to approve payment request.";
        }

        return RedirectToPage(new { year, month });
    }

    public async Task<IActionResult> OnPostRejectPaymentRequestAsync(string requestId, int? year, int? month)
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        var (success, errorMessage) = await _apiClient.RejectBillPaymentRequestAsync(requestId, token);
        if (success)
        {
            Message = "Payment request rejected.";
        }
        else
        {
            ErrorMessage = errorMessage ?? "Failed to reject payment request.";
        }

        return RedirectToPage(new { year, month });
    }
}
