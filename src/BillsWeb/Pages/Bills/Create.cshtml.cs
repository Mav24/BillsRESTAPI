using BillsWeb.Models;
using BillsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;

namespace BillsWeb.Pages.Bills;

public class CreateBillModel : PageModel
{
    private readonly IBillsApiClient _apiClient;

    [BindProperty]
    public BillViewModel Input { get; set; } = new();

    [BindProperty]
    public decimal? TheyOwe { get; set; }

    [BindProperty]
    public string? ShareWith { get; set; }

    [BindProperty]
    public string ShareType { get; set; } = "private";

    [BindProperty]
    [EmailAddress]
    public string? ShareWithEmail { get; set; }

    public string? ErrorMessage { get; set; }

    public HouseholdViewModel? Household { get; set; }

    public string? CurrentUsername { get; set; }

    public CreateBillModel(IBillsApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        Input.Date = DateTime.Now;
        Input.IsPaid = false;

        CurrentUsername = HttpContext.Session.GetString("Username");
        Household = await _apiClient.GetMyHouseholdAsync(token);
        ShareType = Household is not null ? "household" : "private";
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var token = HttpContext.Session.GetString("Token");
        if (string.IsNullOrEmpty(token))
        {
            return RedirectToPage("/Auth/Login");
        }

        if (!ModelState.IsValid)
        {
            CurrentUsername = HttpContext.Session.GetString("Username");
            Household = await _apiClient.GetMyHouseholdAsync(token);
            return Page();
        }

        CurrentUsername = HttpContext.Session.GetString("Username");
        Household = await _apiClient.GetMyHouseholdAsync(token);

        // AmountOverMinimum stores what they owe; default to 0 (you pay the full amount)
        Input.AmountOverMinimum = TheyOwe ?? 0;

        if (string.Equals(ShareType, "email", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(ShareWithEmail) || !new EmailAddressAttribute().IsValid(ShareWithEmail.Trim()))
            {
                ErrorMessage = "Please enter a valid user email to share with.";
                return Page();
            }

            Input.ShareWith = ShareWithEmail.Trim();
        }
        else if (string.Equals(ShareType, "household", StringComparison.OrdinalIgnoreCase) && Household is not null)
        {
            Input.ShareWith = "household";
        }
        else
        {
            Input.ShareWith = "private";
        }

        var (result, errorMessage) = await _apiClient.CreateBillAsync(Input, token);

        if (result == null)
        {
            ErrorMessage = errorMessage ?? "Failed to create bill";
            CurrentUsername = HttpContext.Session.GetString("Username");
            Household = await _apiClient.GetMyHouseholdAsync(token);
            return Page();
        }

        return RedirectToPage("/Bills/Calendar");
    }
}
