using BillsWeb.Models;
using BillsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BillsWeb.Pages.Auth;

public class LoginModel : PageModel
{
    private readonly IBillsApiClient _apiClient;

    [BindProperty]
    public LoginViewModel Input { get; set; } = new();

    public string? ErrorMessage { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }
    
    public bool LoginSuccess { get; set; } = false;

    public LoginModel(IBillsApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    public IActionResult OnGet()
    {
        if (HttpContext.Session.GetString("Token") != null)
        {
            if (!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
            {
                return LocalRedirect(ReturnUrl);
            }

            return RedirectToPage("/Bills/Calendar");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        System.Diagnostics.Debug.WriteLine("=== Login OnPostAsync Started ===");
        
        if (!ModelState.IsValid)
        {
            ErrorMessage = "Please fill in all required fields";
            System.Diagnostics.Debug.WriteLine("ModelState Invalid");
            return Page();
        }

        try
        {
            System.Diagnostics.Debug.WriteLine($"Attempting login for user: {Input.Username}");
            var result = await _apiClient.LoginAsync(Input.Username, Input.Password);
            
            if (result == null)
            {
                ErrorMessage = "Invalid username or password - API returned null";
                System.Diagnostics.Debug.WriteLine("API returned null");
                return Page();
            }

            if (string.IsNullOrEmpty(result.AccessToken))
            {
                ErrorMessage = "Login failed - No access token received";
                System.Diagnostics.Debug.WriteLine("No access token received");
                return Page();
            }

            System.Diagnostics.Debug.WriteLine($"Login successful, setting session");
            HttpContext.Session.SetString("Token", result.AccessToken);
            HttpContext.Session.SetString("RefreshToken", result.RefreshToken);
            HttpContext.Session.SetString("Username", Input.Username);
            
            // Ensure session is saved before returning
            await HttpContext.Session.CommitAsync();
            System.Diagnostics.Debug.WriteLine($"Session committed, Session ID: {HttpContext.Session.Id}");
            // Log Set-Cookie header emitted by the response for debugging
            try
            {
                var setCookie = HttpContext.Response.Headers["Set-Cookie"].ToString();
                System.Diagnostics.Debug.WriteLine($"Response Set-Cookie: {setCookie}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read Set-Cookie header: {ex.Message}");
            }

            // Redirect directly to Bills Index page (use the app path so session cookie is sent)
            // Store tokens and username in persistent HttpOnly cookies so the session can be
            // recovered automatically when in-memory session data is lost (app restart, cache eviction).
            try
            {
                var cookieOptions = new CookieOptions
                {
                    HttpOnly = true,
                    Secure = true,
                    SameSite = SameSiteMode.None,
                    Path = "/",
                    Expires = DateTimeOffset.UtcNow.AddDays(7)
                };
                HttpContext.Response.Cookies.Append("BillsWeb.AuthToken", result.AccessToken, cookieOptions);
                HttpContext.Response.Cookies.Append("BillsWeb.RefreshToken", result.RefreshToken, cookieOptions);
                HttpContext.Response.Cookies.Append("BillsWeb.Username", Input.Username, cookieOptions);
            }
            catch { /* best-effort, ignore on failure */ }

            System.Diagnostics.Debug.WriteLine("Login complete, redirecting to /Bills/Calendar");
            if (!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
            {
                return LocalRedirect(ReturnUrl);
            }

            return RedirectToPage("/Bills/Calendar");
        }
        catch (HttpRequestException ex)
        {
            ErrorMessage = $"Network error: {ex.Message}";
            System.Diagnostics.Debug.WriteLine($"HttpRequestException: {ex}");
            return Page();
        }
        catch (TaskCanceledException ex)
        {
            ErrorMessage = $"Request timeout: {ex.Message}";
            System.Diagnostics.Debug.WriteLine($"TaskCanceledException: {ex}");
            return Page();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error: {ex.GetType().Name} - {ex.Message}";
            System.Diagnostics.Debug.WriteLine($"Exception: {ex}");
            return Page();
        }
    }
}
