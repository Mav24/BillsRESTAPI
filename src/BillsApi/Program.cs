using BillsApi.Data;
using BillsApi.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Load secrets from separate file (not tracked by Git)
builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, reloadOnChange: true);

// Configure Kestrel - use configuration in production, hardcoded port for development
if (builder.Environment.IsDevelopment())
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(5202); // HTTP on all interfaces for development
    });
}

// Production uses Kestrel configuration from appsettings.Production.json

// Add services to the container.
builder.Services.AddOpenApi();

// Add JWT Authentication
var jwtSettings = builder.Configuration.GetSection("Jwt");
var secretKey = jwtSettings["SecretKey"] ?? throw new InvalidOperationException("JWT SecretKey is not configured");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings["Issuer"],
            ValidAudience = jwtSettings["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey))
        };
    });

builder.Services.AddAuthorization();

// Add CORS support with named policy
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.AllowAnyOrigin()
                  .AllowAnyMethod()
                  .AllowAnyHeader();
        }
        else
        {
            var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() 
                                 ?? ["https://yourdomain.com"];
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
    });
});

// Add health checks
builder.Services.AddHealthChecks()
    .AddDbContextCheck<BillsDbContext>();

// Configure SMTP email sender
builder.Services.Configure<BillsApi.Services.SmtpSettings>(builder.Configuration.GetSection("SmtpSettings"));

// Use SmtpEmailSender as the IEmailSender
builder.Services.AddSingleton<BillsApi.Services.IEmailSender, BillsApi.Services.SmtpEmailSender>();

// Add Entity Framework Core with SQLite for dev, SQL Server for production
builder.Services.AddDbContext<BillsDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") 
                           ?? "Data Source=bills.db";
    
    if (builder.Environment.IsDevelopment())
    {
        options.UseSqlite(connectionString);
    }
    else
    {
        options.UseSqlServer(connectionString);
    }
    
    // Suppress the pending model changes warning
    options.ConfigureWarnings(warnings => 
        warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseDeveloperExceptionPage();
}
else
{
    // Temporary: Show detailed errors in production to diagnose issue
    app.UseDeveloperExceptionPage();
}

// Apply CORS policy
app.UseCors();

// Serve static files from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();

// Add authentication and authorization middleware
app.UseAuthentication();
app.UseAuthorization();

// Only redirect to HTTPS in production
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

// Map health check endpoint
app.MapHealthChecks("/health");

// Ensure database is created and migrations are applied
// TEMPORARILY DISABLED - Tables already exist in SQL Server
// using (var scope = app.Services.CreateScope())
// {
//     var db = scope.ServiceProvider.GetRequiredService<BillsDbContext>();
//     db.Database.Migrate();
// }

// POST /auth/register - Register a new user
app.MapPost("/auth/register", async (RegisterRequest request, BillsDbContext db, IConfiguration config) =>
{
    if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length < 3)
    {
        return Results.BadRequest(new { error = "Username must be at least 3 characters" });
    }
    if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 6)
    {
        return Results.BadRequest(new { error = "Password must be at least 6 characters" });
    }
    // Validate email
    if (string.IsNullOrWhiteSpace(request.Email))
    {
        return Results.BadRequest(new { error = "Email is required" });
    }

    // Check if username or email already exists
    if (await db.Users.AnyAsync(u => u.Username == request.Username))
    {
        return Results.BadRequest(new { error = "Username already exists" });
    }

    if (await db.Users.AnyAsync(u => u.Email == request.Email))
    {
        return Results.BadRequest(new { error = "Email already exists" });
    }

    var user = new User
    {
        Id = Guid.NewGuid().ToString(),
        Username = request.Username,
        Email = request.Email,
        PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password)
    };

    db.Users.Add(user);
    await db.SaveChangesAsync();

    // Generate tokens so the client can sign in immediately
    var jwtSettingsLocal = config.GetSection("Jwt");
    var secretKeyLocal = jwtSettingsLocal["SecretKey"]!;
    var accessToken = GenerateAccessToken(user, jwtSettingsLocal, secretKeyLocal);
    var refreshToken = await GenerateRefreshTokenAsync(user.Id, db);

    return Results.Ok(new { accessToken, refreshToken = refreshToken.Token, expiresIn = 900 });
})
.WithName("Register");

// POST /auth/login - Login and get JWT + Refresh token
app.MapPost("/auth/login", async (LoginRequest request, BillsDbContext db, IConfiguration config) =>
{
    var user = await db.Users.FirstOrDefaultAsync(u => u.Username == request.Username);
    
    if (user is null || !BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
    {
        return Results.Unauthorized();
    }

    var jwtSettings = config.GetSection("Jwt");
    var secretKey = jwtSettings["SecretKey"]!;
    var accessToken = GenerateAccessToken(user, jwtSettings, secretKey);
    var refreshToken = await GenerateRefreshTokenAsync(user.Id, db);

    return Results.Ok(new 
    { 
        accessToken,
        refreshToken = refreshToken.Token,
        expiresIn = 900 // 15 minutes in seconds
    });
})
.WithName("Login");

// POST /auth/refresh - Get new access token using refresh token
app.MapPost("/auth/refresh", async (RefreshRequest request, BillsDbContext db, IConfiguration config) =>
{
    var storedToken = await db.RefreshTokens
        .Include(rt => rt.User)
        .FirstOrDefaultAsync(rt => rt.Token == request.RefreshToken);

    if (storedToken is null || storedToken.IsRevoked || storedToken.ExpiresAt < DateTime.UtcNow)
    {
        return Results.Unauthorized();
    }

    // Revoke old refresh token (rotation for security)
    storedToken.IsRevoked = true;

    var jwtSettings = config.GetSection("Jwt");
    var secretKey = jwtSettings["SecretKey"]!;
    var accessToken = GenerateAccessToken(storedToken.User!, jwtSettings, secretKey);
    var newRefreshToken = await GenerateRefreshTokenAsync(storedToken.UserId, db);

    await db.SaveChangesAsync();

    return Results.Ok(new 
    { 
        accessToken,
        refreshToken = newRefreshToken.Token,
        expiresIn = 900
    });
})
.WithName("RefreshToken");

// POST /auth/logout - Revoke refresh token
app.MapPost("/auth/logout", async (RefreshRequest request, BillsDbContext db) =>
{
    var storedToken = await db.RefreshTokens
        .FirstOrDefaultAsync(rt => rt.Token == request.RefreshToken);

    if (storedToken is not null)
    {
        storedToken.IsRevoked = true;
        await db.SaveChangesAsync();
    }

    return Results.Ok(new { message = "Logged out successfully" });
})
.WithName("Logout");

// POST /auth/forgot-password - send reset email
app.MapPost("/auth/forgot-password", async (ForgotPasswordRequest request, BillsDbContext db, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    const string genericMessage = "If an account with that email exists, you will receive a password reset email.";

    var user = await db.Users.FirstOrDefaultAsync(u => u.Email == request.Email);
    if (user is null)
    {
        return Results.Ok(new { message = genericMessage });
    }

    // generate token
    var tokenBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    var token = Convert.ToBase64String(tokenBytes);

    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token))).Replace("-", "").ToLowerInvariant();

    var reset = new BillsApi.Models.PasswordResetToken
    {
        Id = Guid.NewGuid().ToString(),
        UserId = user.Id,
        TokenHash = tokenHash,
        ExpiresAt = DateTime.UtcNow.AddHours(1),
        Used = false
    };

    db.PasswordResetTokens.Add(reset);
    await db.SaveChangesAsync();

    var baseUrl = config["Auth:ResetPasswordBaseUrl"] ?? "";
    var resetUrl = $"{baseUrl}?token={Uri.EscapeDataString(token)}&uid={Uri.EscapeDataString(user.Id)}";

    var html = $"<p>If you requested a password reset, click the link below (expires in 1 hour):</p><p><a href=\"{resetUrl}\">Reset password</a></p>";

    try
    {
        await emailSender.SendAsync(request.Email, "Password reset", html);
    }
    catch (Exception ex)
    {
        // Do not reveal email errors to the caller. Log for diagnostics.
        logger.LogError(ex, "Failed to send password reset email to {Email}", request.Email);
    }

    return Results.Ok(new { message = genericMessage });
})
.WithName("ForgotPassword");

// POST /auth/reset-password - accept token and new password
app.MapPost("/auth/reset-password", async (ResetPasswordRequest request, BillsDbContext db) =>
{
    var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId);
    if (user is null)
        return Results.BadRequest(new { message = "Invalid token or user." });

    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(request.Token))).Replace("-", "").ToLowerInvariant();

    var tokenEntry = await db.PasswordResetTokens
        .Where(t => t.UserId == user.Id && !t.Used && t.ExpiresAt > DateTime.UtcNow && t.TokenHash == tokenHash)
        .FirstOrDefaultAsync();

    if (tokenEntry is null)
        return Results.BadRequest(new { message = "Invalid or expired token." });

    // Update password
    user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
    tokenEntry.Used = true;

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Password updated." });
})
.WithName("ResetPassword");

// PATCH /auth/email - Update authenticated user's email address
app.MapPatch("/auth/email", async (UpdateEmailRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    // Validate current password
    if (string.IsNullOrWhiteSpace(request.CurrentPassword))
    {
        return Results.BadRequest(new { error = "Current password is required" });
    }

    if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, userEntity.PasswordHash))
    {
        return Results.BadRequest(new { error = "Current password is incorrect" });
    }

    // Validate email
    if (string.IsNullOrWhiteSpace(request.Email))
    {
        return Results.BadRequest(new { error = "Email is required" });
    }

    // Check if email is already in use by another user
    var emailExists = await db.Users.AnyAsync(u => u.Email == request.Email && u.Id != userId);
    if (emailExists)
    {
        return Results.BadRequest(new { error = "Email already in use" });
    }

    // Update the email
    userEntity.Email = request.Email.Trim();
    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Email updated successfully", email = userEntity.Email });
})
.RequireAuthorization()
.WithName("UpdateEmail");

// DELETE /auth/account - Delete authenticated user account and all associated data
app.MapDelete("/auth/account", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    // Save household ID if user is in one (for cleanup check after deletion)
    var householdId = userEntity.HouseholdId;

    // Delete all bills for this user
    var bills = await db.Bills.Where(b => b.UserId == userId).ToListAsync();
    db.Bills.RemoveRange(bills);

    // Delete all refresh tokens
    var refreshTokens = await db.RefreshTokens.Where(rt => rt.UserId == userId).ToListAsync();
    db.RefreshTokens.RemoveRange(refreshTokens);

    // Delete all password reset tokens
    var resetTokens = await db.PasswordResetTokens.Where(rt => rt.UserId == userId).ToListAsync();
    db.PasswordResetTokens.RemoveRange(resetTokens);

    // Delete all household invitations sent by this user
    var invitationsSent = await db.HouseholdInvitations.Where(hi => hi.InvitedByUserId == userId).ToListAsync();
    db.HouseholdInvitations.RemoveRange(invitationsSent);

    // Delete all household invitations sent to this user's email
    var invitationsReceived = await db.HouseholdInvitations.Where(hi => hi.Email == userEntity.Email).ToListAsync();
    db.HouseholdInvitations.RemoveRange(invitationsReceived);

    // Delete all bill shares (both shared by and shared with this user)
    var sharesBy = await db.BillShares.Where(s => s.SharedByUserId == userId).ToListAsync();
    db.BillShares.RemoveRange(sharesBy);
    var sharesWith = await db.BillShares.Where(s => s.SharedWithUserId == userId).ToListAsync();
    db.BillShares.RemoveRange(sharesWith);

    // Delete all pending bill share invitations sent by or sent to this user
    var pendingShareInvitations = await db.BillShareInvitations
        .Where(i => i.FromUserId == userId || i.ToUserId == userId)
        .ToListAsync();
    db.BillShareInvitations.RemoveRange(pendingShareInvitations);

    // Delete bill payment approval requests owned by or requested by this user
    var pendingPaymentApprovals = await db.BillPaymentApprovalRequests
        .Where(r => r.OwnerUserId == userId || r.RequesterUserId == userId)
        .ToListAsync();
    db.BillPaymentApprovalRequests.RemoveRange(pendingPaymentApprovals);

    // Delete the user
    db.Users.Remove(userEntity);

    // If user was in a household, check if it's now empty and delete if so
    if (householdId is not null)
    {
        // Exclude the current user being deleted from the count
        var remainingMembers = await db.Users.CountAsync(u => u.HouseholdId == householdId && u.Id != userId);
        if (remainingMembers == 0)
        {
            var household = await db.Households.FindAsync(householdId.Value);
            if (household is not null)
            {
                // Delete all invitations to this household as well
                var householdInvitations = await db.HouseholdInvitations.Where(hi => hi.HouseholdId == householdId.Value).ToListAsync();
                db.HouseholdInvitations.RemoveRange(householdInvitations);
                
                db.Households.Remove(household);
            }
        }
    }

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Account and all associated data deleted successfully" });
})
.RequireAuthorization()
.WithName("DeleteAccount");

// GET /bills - Get all bills for the authenticated user OR their household, plus bills shared with them
app.MapGet("/bills", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    List<Bill> ownBills;

    // If user is in a household, return all household bills + their own private/specifically-shared bills
    if (userEntity.HouseholdId is not null)
    {
        ownBills = await db.Bills
            .Where(b => b.HouseholdId == userEntity.HouseholdId || b.UserId == userId)
            .ToListAsync();
    }
    else
    {
        // Otherwise, return only their personal bills
        ownBills = await db.Bills.Where(b => b.UserId == userId).ToListAsync();
    }

    // Load share details for own bills (separate query so it can fail gracefully)
    var ownBillIds = ownBills.Select(b => b.Id).ToList();
    var sharesByBillId = new Dictionary<int, List<string>>();
    try
    {
        var shares = await db.BillShares
            .Where(s => ownBillIds.Contains(s.BillId))
            .Include(s => s.SharedWithUser)
            .ToListAsync();

        sharesByBillId = shares
            .GroupBy(s => s.BillId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(s => s.SharedWithUser?.Username ?? "Unknown").ToList());
    }
    catch (Microsoft.Data.SqlClient.SqlException)
    {
        // BillShares table may not exist yet
    }
    catch (Microsoft.Data.Sqlite.SqliteException)
    {
        // BillShares table may not exist yet (dev/SQLite)
    }

    // Also include bills shared with this user (from outside their household)
    var sharedBillResults = new List<object>();
    try
    {
        var sharedBills = await db.BillShares
            .Where(s => s.SharedWithUserId == userId)
            .Include(s => s.Bill)
            .Include(s => s.SharedByUser)
            .Select(s => new
            {
                s.Bill!.Id,
                s.Bill.UserId,
                s.Bill.HouseholdId,
                s.Bill.BillName,
                s.Bill.Amount,
                s.Bill.Date,
                s.Bill.AmountOverMinimum,
                s.Bill.IsPaid,
                s.Bill.PaidDate,
                SharedBy = (string?)s.SharedByUser!.Username,
                IsShared = true,
                ShareWith = (string?)null,
                SharedWithNames = new List<string>()
            })
            .ToListAsync();
        sharedBillResults.AddRange(sharedBills.Cast<object>());
    }
    catch (Microsoft.Data.SqlClient.SqlException)
    {
        // BillShares table may not exist yet; gracefully return only own bills
    }
    catch (Microsoft.Data.Sqlite.SqliteException)
    {
        // BillShares table may not exist yet (dev/SQLite)
    }

    // Mark own bills so the client can distinguish
    var ownBillResults = ownBills.Select(b =>
    {
        sharesByBillId.TryGetValue(b.Id, out var sharedWithNames);
        return (object)new
        {
            b.Id,
            b.UserId,
            b.HouseholdId,
            b.BillName,
            b.Amount,
            b.Date,
            b.AmountOverMinimum,
            b.IsPaid,
            b.PaidDate,
            SharedBy = (string?)null,
            IsShared = false,
            ShareWith = b.HouseholdId != null
                ? "household"
                : (sharedWithNames != null && sharedWithNames.Count > 0)
                    ? "individual"
                    : (string?)null,
            SharedWithNames = sharedWithNames ?? new List<string>()
        };
    });

    return Results.Ok(ownBillResults.Concat(sharedBillResults));
})
.RequireAuthorization()
.WithName("GetAllBills");

// GET /bills/{id} - Get single bill (must be owned by user, in their household, or shared with them)
app.MapGet("/bills/{id}", async (int id, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    Bill? bill;

    // If in household, can access any household bill or their own bill
    if (userEntity.HouseholdId is not null)
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && (b.HouseholdId == userEntity.HouseholdId || b.UserId == userId));
    }
    else
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && b.UserId == userId);
    }

    // Also check if the bill is shared with this user
    if (bill is null)
    {
        try
        {
            var shared = await db.BillShares
                .Include(s => s.Bill)
                .FirstOrDefaultAsync(s => s.BillId == id && s.SharedWithUserId == userId);
            bill = shared?.Bill;
        }
        catch (Microsoft.Data.SqlClient.SqlException) { }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    return bill is not null
        ? Results.Ok(new
        {
            bill.Id,
            bill.UserId,
            bill.HouseholdId,
            bill.BillName,
            bill.Amount,
            bill.Date,
            bill.AmountOverMinimum,
            bill.IsPaid,
            bill.PaidDate
        })
        : Results.NotFound(new { error = "Bill not found" });
})
.RequireAuthorization()
.WithName("GetBillById");
// POST /bills - Create a new bill with visibility control
app.MapPost("/bills", async (BillInput input, BillsDbContext db, ClaimsPrincipal user, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    // Input validation
    if (string.IsNullOrWhiteSpace(input.BillName))
    {
        return Results.BadRequest(new { error = "BillName is required" });
    }
    if (input.BillName.Length > 200)
    {
        return Results.BadRequest(new { error = "BillName cannot exceed 200 characters" });
    }
    if (input.Amount < 0)
    {
        return Results.BadRequest(new { error = "Amount cannot be negative" });
    }
    if (input.AmountOverMinimum < 0)
    {
        return Results.BadRequest(new { error = "AmountOverMinimum cannot be negative" });
    }

    // Determine visibility based on ShareWith
    var shareWith = input.ShareWith?.Trim().ToLowerInvariant() ?? "";
    Guid? householdId = null;
    User? shareTarget = null;

    if (shareWith == "household" && userEntity.HouseholdId is not null)
    {
        householdId = userEntity.HouseholdId;
    }
    else if (shareWith != "" && shareWith != "private" && shareWith != "household")
    {
        // ShareWith is a specific email
        shareTarget = await db.Users.FirstOrDefaultAsync(u => u.Email == input.ShareWith);
        if (shareTarget is null)
        {
            return Results.BadRequest(new { error = "No user found with that email" });
        }
        if (shareTarget.Id == userId)
        {
            return Results.BadRequest(new { error = "You cannot share a bill with yourself" });
        }
    }

    var bill = new Bill
    {
        UserId = userId,
        HouseholdId = householdId,
        BillName = input.BillName.Trim(),
        Amount = input.Amount,
        Date = input.Date,
        AmountOverMinimum = input.AmountOverMinimum,
        IsPaid = input.IsPaid,
        PaidDate = input.PaidDate
    };

    db.Bills.Add(bill);
    await db.SaveChangesAsync();

    // Create pending invitation if sharing with a specific person
    if (shareTarget is not null)
    {
        var existingShare = await db.BillShares
            .FirstOrDefaultAsync(s => s.BillId == bill.Id && s.SharedWithUserId == shareTarget.Id);

        if (existingShare is not null)
        {
            return Results.BadRequest(new { error = "This bill is already shared with that user" });
        }

        // Remove any existing active invitation for this bill+recipient
        var existingInvitations = await db.BillShareInvitations
            .Where(i => i.BillId == bill.Id &&
                        i.ToUserId == shareTarget.Id &&
                        !i.Accepted &&
                        !i.Declined &&
                        i.ExpiresAt > DateTime.UtcNow)
            .ToListAsync();
        db.BillShareInvitations.RemoveRange(existingInvitations);

        var tokenBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(tokenBytes);

        using var sha = System.Security.Cryptography.SHA256.Create();
        var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token))).Replace("-", "").ToLowerInvariant();

        var invitation = new BillShareInvitation
        {
            Id = Guid.NewGuid().ToString(),
            BillId = bill.Id,
            FromUserId = userId,
            ToUserId = shareTarget.Id,
            ToEmail = shareTarget.Email,
            TokenHash = tokenHash,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
            Accepted = false,
            Declined = false
        };

        db.BillShareInvitations.Add(invitation);
        await db.SaveChangesAsync();

        var baseUrl = config["Auth:BillShareInvitationBaseUrl"]
                      ?? config["AppLinks:WebAppUrl"]
                      ?? "";

        var acceptLink = string.IsNullOrWhiteSpace(baseUrl)
            ? $"Token: {token}"
            : $"{baseUrl.TrimEnd('/')}/Bills/Calendar?shareToken={Uri.EscapeDataString(token)}";

        var html = $@"
            <h2>{userEntity.Username} shared a bill with you</h2>
            <p><strong>{bill.BillName}</strong> for <strong>{bill.Amount:C}</strong> was shared with your account.</p>
            <p>Please review and accept this bill share in your Bills app/web account.</p>
            <p>Share token: <code>{token}</code></p>
            <p>Quick link: <a href=""{acceptLink}"">Open Bills</a></p>
            <p><em>This request expires in 7 days.</em></p>
        ";

        try
        {
            await emailSender.SendAsync(shareTarget.Email, $"Bill share request from {userEntity.Username}", html);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send bill share invitation email to {Email}", shareTarget.Email);
            return Results.Problem("Bill created, but failed to send share invitation email");
        }
    }

    return Results.Created($"/bills/{bill.Id}", new
    {
        bill.Id,
        bill.UserId,
        bill.HouseholdId,
        bill.BillName,
        bill.Amount,
        bill.Date,
        bill.AmountOverMinimum,
        bill.IsPaid,
        bill.PaidDate
    });
})
.RequireAuthorization()
.WithName("CreateBill");
// PUT /bills/{id} - Update bill (must be owned by user or in same household)
app.MapPut("/bills/{id}", async (int id, BillInput input, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    // Input validation
    if (string.IsNullOrWhiteSpace(input.BillName))
    {
        return Results.BadRequest(new { error = "BillName is required" });
    }
    if (input.BillName.Length > 200)
    {
        return Results.BadRequest(new { error = "BillName cannot exceed 200 characters" });
    }
    if (input.Amount < 0)
    {
        return Results.BadRequest(new { error = "Amount cannot be negative" });
    }
    if (input.AmountOverMinimum < 0)
    {
        return Results.BadRequest(new { error = "AmountOverMinimum cannot be negative" });
    }

    Bill? bill;

    // If in household, can update any household bill
    if (userEntity.HouseholdId is not null)
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && (b.HouseholdId == userEntity.HouseholdId || b.UserId == userId));
    }
    else
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && b.UserId == userId);
    }

    if (bill is null)
    {
        return Results.NotFound(new { error = "Bill not found" });
    }

    // Only the bill owner can change sharing settings
    if (bill.UserId == userId && input.ShareWith is not null)
    {
        var shareWith = input.ShareWith.Trim().ToLowerInvariant();

        // Remove existing shares for this bill
        var existingShares = await db.BillShares.Where(s => s.BillId == id).ToListAsync();
        db.BillShares.RemoveRange(existingShares);

        if (shareWith == "household" && userEntity.HouseholdId is not null)
        {
            bill.HouseholdId = userEntity.HouseholdId;
        }
        else if (shareWith == "private" || shareWith == "")
        {
            bill.HouseholdId = null;
        }
        else
        {
            // Specific email
            bill.HouseholdId = null;
            var shareTarget = await db.Users.FirstOrDefaultAsync(u => u.Email == input.ShareWith);
            if (shareTarget is not null && shareTarget.Id != userId)
            {
                var share = new BillShare
                {
                    BillId = bill.Id,
                    SharedByUserId = userId,
                    SharedWithUserId = shareTarget.Id,
                    SharedAt = DateTime.UtcNow
                };
                db.BillShares.Add(share);
            }
        }
    }

    bill.BillName = input.BillName.Trim();
    bill.Amount = input.Amount;
    bill.Date = input.Date;
    bill.AmountOverMinimum = input.AmountOverMinimum;
    bill.IsPaid = input.IsPaid;
    bill.PaidDate = input.PaidDate;

    await db.SaveChangesAsync();

    return Results.Ok(new
    {
        bill.Id,
        bill.UserId,
        bill.HouseholdId,
        bill.BillName,
        bill.Amount,
        bill.Date,
        bill.AmountOverMinimum,
        bill.IsPaid,
        bill.PaidDate
    });
})
.RequireAuthorization()
.WithName("UpdateBill");
// DELETE /bills/{id} - Delete bill (must be in same household or owned by user)
app.MapDelete("/bills/{id}", async (int id, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    Bill? bill;

    // If in household, can delete any household bill or their own bill
    if (userEntity.HouseholdId is not null)
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && (b.HouseholdId == userEntity.HouseholdId || b.UserId == userId));
    }
    else
    {
        bill = await db.Bills.FirstOrDefaultAsync(b => 
            b.Id == id && b.UserId == userId);
    }

    if (bill is null)
    {
        return Results.NotFound(new { error = "Bill not found" });
    }

    db.Bills.Remove(bill);
    await db.SaveChangesAsync();

    return Results.NoContent();
})
.RequireAuthorization()
.WithName("DeleteBill");

// ============ HOUSEHOLD ENDPOINTS ============

// GET /households/my-household - Get current user's household
app.MapGet("/households/my-household", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users
        .Include(u => u.Household)
        .ThenInclude(h => h!.Members)
        .FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity?.Household is null)
    {
        return Results.Ok(new { household = (object?)null });
    }

    var householdDto = new
    {
        id = userEntity.Household.Id,
        name = userEntity.Household.Name,
        createdAt = userEntity.Household.CreatedAt,
        ownerUserId = userEntity.Household.OwnerUserId,
        members = userEntity.Household.Members.Select(m => new
        {
            id = m.Id,
            username = m.Username,
            email = m.Email
        }).ToList()
    };

    return Results.Ok(new { household = householdDto });
})
.RequireAuthorization()
.WithName("GetMyHousehold");

// POST /households - Create new household
app.MapPost("/households", async (CreateHouseholdRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(request.Name))
    {
        return Results.BadRequest(new { error = "Household name is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users.FindAsync(userId);

    if (userEntity is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    if (userEntity.HouseholdId is not null)
    {
        return Results.BadRequest(new { error = "You are already in a household. Leave your current household first." });
    }

    var household = new Household
    {
        Id = Guid.NewGuid(),
        Name = request.Name.Trim(),
        CreatedAt = DateTime.UtcNow,
        OwnerUserId = userId
    };

    db.Households.Add(household);
    userEntity.HouseholdId = household.Id;

    // Only migrate existing bills to household if user chose to share them
    if (request.ShareExistingBills)
    {
        var userBills = await db.Bills.Where(b => b.UserId == userId).ToListAsync();
        foreach (var bill in userBills)
        {
            bill.HouseholdId = household.Id;
        }
    }

    await db.SaveChangesAsync();

    return Results.Created($"/households/my-household", new
    {
        id = household.Id,
        name = household.Name,
        createdAt = household.CreatedAt,
        members = new[]
        {
            new { id = userEntity.Id, username = userEntity.Username, email = userEntity.Email }
        }
    });
})
.RequireAuthorization()
.WithName("CreateHousehold");

// POST /households/invite - Send invitation email to user
app.MapPost("/households/invite", async (InviteRequest request, BillsDbContext db, ClaimsPrincipal user, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.Email))
    {
        return Results.BadRequest(new { error = "Email is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var currentUser = await db.Users
        .Include(u => u.Household)
        .FirstOrDefaultAsync(u => u.Id == userId);

    if (currentUser?.HouseholdId is null)
    {
        return Results.BadRequest(new { error = "You must be in a household to invite others" });
    }

    var household = await db.Households.FirstOrDefaultAsync(h => h.Id == currentUser.HouseholdId.Value);
    if (household is null)
    {
        return Results.NotFound(new { error = "Household not found" });
    }

    if (household.OwnerUserId != userId)
    {
        return Results.Forbid();
    }

    // Check if user with this email exists in database
    var existingUser = await db.Users.FirstOrDefaultAsync(u => u.Email == request.Email);
    if (existingUser is null)
    {
        return Results.BadRequest(new { error = "No user found with that email. They must create an account first." });
    }
    
    if (existingUser.HouseholdId is not null)
    {
        return Results.BadRequest(new { error = "That user is already in a household" });
    }

    // Check for existing pending invitation and delete it (allow resending)
    var existingInvitation = await db.HouseholdInvitations
        .FirstOrDefaultAsync(i => i.Email == request.Email && 
                                  i.HouseholdId == currentUser.HouseholdId.Value && 
                                  !i.Accepted);
    
    if (existingInvitation is not null)
    {
        // Delete old invitation to allow resending
        db.HouseholdInvitations.Remove(existingInvitation);
        await db.SaveChangesAsync();
    }

    // Generate invitation token
    var tokenBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    var token = Convert.ToBase64String(tokenBytes);

    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token))).Replace("-", "").ToLowerInvariant();

    var invitation = new HouseholdInvitation
    {
        Id = Guid.NewGuid().ToString(),
        HouseholdId = currentUser.HouseholdId.Value,
        Email = request.Email,
        TokenHash = tokenHash,
        InvitedByUserId = userId,
        CreatedAt = DateTime.UtcNow,
        ExpiresAt = DateTime.UtcNow.AddDays(7),
        Accepted = false,
        ShareInviterBills = request.ShareExistingBills
    };

    db.HouseholdInvitations.Add(invitation);
    await db.SaveChangesAsync();

    // Send invitation email
    var baseUrl = config["Auth:HouseholdInvitationBaseUrl"] ?? "https://bills.dukesducks.ca/billsapi";
    var acceptUrl = $"{baseUrl}/household-invitation?token={Uri.EscapeDataString(token)}";

    var html = $@"
        <h2>You've been invited to join {household.Name}!</h2>
        <p>{currentUser.Username} has invited you to join their household on Bills Tracker.</p>
        <p>By accepting, you'll be able to share and view bills together.</p>
        <p><a href=""{acceptUrl}"" style=""display: inline-block; padding: 10px 20px; background-color: #007bff; color: white; text-decoration: none; border-radius: 5px;"">Accept Invitation</a></p>
        <p>Or copy and paste this link: {acceptUrl}</p>
        <p><em>This invitation expires in 7 days.</em></p>
    ";

    try
    {
        await emailSender.SendAsync(request.Email, $"Invitation to join {household.Name}", html);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to send household invitation email to {Email}", request.Email);
        return Results.Problem("Failed to send invitation email");
    }

    return Results.Ok(new { message = $"Invitation sent to {request.Email}" });
})
.RequireAuthorization()
.WithName("InviteToHousehold");

// GET /household-invitation - Display invitation acceptance page
app.MapGet("/household-invitation", async (HttpContext context, BillsDbContext db, IConfiguration config, string? token) =>
{
    if (string.IsNullOrWhiteSpace(token))
    {
        return Results.Content(GetInvitationErrorPage("Invalid invitation link"), "text/html");
    }

    // Hash the token to look up in database
    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token))).Replace("-", "").ToLowerInvariant();

    var invitation = await db.HouseholdInvitations
        .Include(i => i.Household)
        .Include(i => i.InvitedByUser)
        .FirstOrDefaultAsync(i => i.TokenHash == tokenHash);

    if (invitation is null || invitation.ExpiresAt < DateTime.UtcNow || invitation.Accepted)
    {
        return Results.Content(GetInvitationErrorPage("This invitation is invalid or has expired"), "text/html");
    }

    var googlePlayUrl = config["AppLinks:GooglePlayUrl"] ?? "";
    var appStoreUrl = config["AppLinks:AppStoreUrl"] ?? "";
    var webAppUrl = config["AppLinks:WebAppUrl"] ?? "";

    return Results.Content(GetInvitationAcceptancePage(invitation.Household!.Name, invitation.InvitedByUser!.Username, invitation.Email, token, googlePlayUrl, appStoreUrl, webAppUrl), "text/html");
})
.WithName("HouseholdInvitationPage");

// POST /households/accept-invitation - Accept household invitation
app.MapPost("/households/accept-invitation", async (AcceptInvitationRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(request.Token))
    {
        return Results.BadRequest(new { error = "Token is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var currentUser = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (currentUser is null)
    {
        return Results.NotFound(new { error = "User not found" });
    }

    if (currentUser.HouseholdId is not null)
    {
        return Results.BadRequest(new { error = "You are already in a household" });
    }

    // Hash token and find invitation
    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(request.Token))).Replace("-", "").ToLowerInvariant();

    var invitation = await db.HouseholdInvitations
        .Include(i => i.Household)
        .FirstOrDefaultAsync(i => i.TokenHash == tokenHash && 
                                  i.Email == currentUser.Email && 
                                  !i.Accepted && 
                                  i.ExpiresAt > DateTime.UtcNow);

    if (invitation is null)
    {
        return Results.BadRequest(new { error = "Invalid or expired invitation" });
    }

    // Accept invitation - add user to household
    currentUser.HouseholdId = invitation.HouseholdId;
    invitation.Accepted = true;
    invitation.AcceptedAt = DateTime.UtcNow;

    // Only migrate the new member's bills to the household if they chose to share
    if (request.ShareExistingBills)
    {
        var userBills = await db.Bills.Where(b => b.UserId == userId).ToListAsync();
        foreach (var bill in userBills)
        {
            bill.HouseholdId = invitation.HouseholdId;
        }
    }

    // If the inviter chose to share their existing bills, set HouseholdId on the inviter's
    // personal bills that don't already belong to the household
    if (invitation.ShareInviterBills)
    {
        var inviterBills = await db.Bills
            .Where(b => b.UserId == invitation.InvitedByUserId && b.HouseholdId == null)
            .ToListAsync();
        foreach (var bill in inviterBills)
        {
            bill.HouseholdId = invitation.HouseholdId;
        }
    }

    await db.SaveChangesAsync();

    return Results.Ok(new { 
        message = "Successfully joined household!", 
        householdName = invitation.Household!.Name 
    });
})
.RequireAuthorization()
.WithName("AcceptHouseholdInvitation");

// POST /households/leave - Leave current household
app.MapPost("/households/leave", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var userEntity = await db.Users
        .Include(u => u.Household)
        .ThenInclude(h => h!.Members)
        .FirstOrDefaultAsync(u => u.Id == userId);

    if (userEntity?.HouseholdId is null)
    {
        return Results.BadRequest(new { error = "You are not in a household" });
    }

    var householdId = userEntity.HouseholdId.Value;
    var household = await db.Households.FirstOrDefaultAsync(h => h.Id == householdId);
    userEntity.HouseholdId = null;

    // Keep their bills but remove household association
    var userBills = await db.Bills.Where(b => b.UserId == userId).ToListAsync();
    foreach (var bill in userBills)
    {
        bill.HouseholdId = null;
    }

    // Remove all bill shares involving this user (shared by them or shared with them)
    var userBillShares = await db.BillShares
        .Where(s => s.SharedByUserId == userId || s.SharedWithUserId == userId)
        .ToListAsync();
    db.BillShares.RemoveRange(userBillShares);

    // Check if household is now empty
    var remainingMembers = await db.Users.CountAsync(u => u.HouseholdId == householdId && u.Id != userId);
    if (remainingMembers == 0)
    {
        if (household is not null)
        {
            db.Households.Remove(household);
        }
    }
    else if (household?.OwnerUserId == userId)
    {
        var nextOwnerId = await db.Users
            .Where(u => u.HouseholdId == householdId && u.Id != userId)
            .Select(u => u.Id)
            .FirstOrDefaultAsync();

        household.OwnerUserId = nextOwnerId;
    }

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Left household successfully" });
})
.RequireAuthorization()
.WithName("LeaveHousehold");

// DELETE /households/members/{memberId} - Remove member from household
app.MapDelete("/households/members/{memberId}", async (string memberId, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var currentUser = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (currentUser?.HouseholdId is null)
    {
        return Results.BadRequest(new { error = "You are not in a household" });
    }

    var household = await db.Households.FirstOrDefaultAsync(h => h.Id == currentUser.HouseholdId.Value);
    if (household is null)
    {
        return Results.NotFound(new { error = "Household not found" });
    }

    if (household.OwnerUserId != userId)
    {
        return Results.Forbid();
    }

    if (memberId == userId)
    {
        return Results.BadRequest(new { error = "Use leave household to remove yourself" });
    }

    var memberToRemove = await db.Users.FirstOrDefaultAsync(u => u.Id == memberId);

    if (memberToRemove is null)
    {
        return Results.NotFound(new { error = "Member not found" });
    }

    if (memberToRemove.HouseholdId != currentUser.HouseholdId)
    {
        return Results.BadRequest(new { error = "That user is not in your household" });
    }

    if (memberToRemove.Id == household.OwnerUserId)
    {
        return Results.BadRequest(new { error = "You cannot remove the main account holder" });
    }

    memberToRemove.HouseholdId = null;

    // Keep their bills but remove household association
    var memberBills = await db.Bills.Where(b => b.UserId == memberId).ToListAsync();
    foreach (var bill in memberBills)
    {
        bill.HouseholdId = null;
    }

    // Remove all bill shares involving this member (shared by them or shared with them)
    var memberBillShares = await db.BillShares
        .Where(s => s.SharedByUserId == memberId || s.SharedWithUserId == memberId)
        .ToListAsync();
    db.BillShares.RemoveRange(memberBillShares);

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Member removed from household successfully" });
})
.RequireAuthorization()
.WithName("RemoveMember");

// DELETE /households - Delete the entire household (creator only)
app.MapDelete("/households", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var currentUser = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

    if (currentUser?.HouseholdId is null)
    {
        return Results.BadRequest(new { error = "You are not in a household" });
    }

    var household = await db.Households
        .Include(h => h.Members)
        .FirstOrDefaultAsync(h => h.Id == currentUser.HouseholdId);

    if (household is null)
    {
        return Results.NotFound(new { error = "Household not found" });
    }

    // Remove household association from all members
    foreach (var member in household.Members)
    {
        member.HouseholdId = null;
    }

    // Remove household association from all bills
    var householdBills = await db.Bills.Where(b => b.HouseholdId == household.Id).ToListAsync();
    foreach (var bill in householdBills)
    {
        bill.HouseholdId = null;
    }

    // Remove all bill shares for bills that belonged to this household
    var householdBillIds = householdBills.Select(b => b.Id).ToList();
    var householdBillShares = await db.BillShares
        .Where(s => householdBillIds.Contains(s.BillId))
        .ToListAsync();
    db.BillShares.RemoveRange(householdBillShares);

    // Delete the household (invitations will cascade delete automatically)
    db.Households.Remove(household);
    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Household deleted successfully. All members have been returned to personal mode." });
})
.RequireAuthorization()
.WithName("DeleteHousehold");

// ============ BILL SHARING ENDPOINTS ============

// POST /bills/{id}/payment-request - Recipient requests owner approval to mark shared bill paid
app.MapPost("/bills/{id}/payment-request", async (int id, BillsDbContext db, ClaimsPrincipal user, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var share = await db.BillShares
        .Include(s => s.Bill)
        .FirstOrDefaultAsync(s => s.BillId == id && s.SharedWithUserId == userId);

    if (share is null || share.Bill is null)
    {
        return Results.NotFound(new { error = "Shared bill not found" });
    }

    var bill = share.Bill;
    if (bill.UserId == userId)
    {
        return Results.BadRequest(new { error = "Bill owner does not need approval request" });
    }

    if (bill.HouseholdId is not null)
    {
        return Results.BadRequest(new { error = "Payment approval requests are only for non-household shared bills" });
    }

    if (bill.IsPaid)
    {
        return Results.BadRequest(new { error = "Bill is already marked as paid" });
    }

    var existingPending = await db.BillPaymentApprovalRequests
        .FirstOrDefaultAsync(r =>
            r.BillId == id &&
            r.RequesterUserId == userId &&
            !r.Approved &&
            !r.Rejected);

    if (existingPending is not null)
    {
        return Results.BadRequest(new { error = "A payment approval request is already pending for this bill" });
    }

    var request = new BillPaymentApprovalRequest
    {
        Id = Guid.NewGuid().ToString(),
        BillId = bill.Id,
        OwnerUserId = bill.UserId,
        RequesterUserId = userId,
        RequestedAt = DateTime.UtcNow,
        Approved = false,
        Rejected = false
    };

    db.BillPaymentApprovalRequests.Add(request);
    await db.SaveChangesAsync();

    // Best-effort notification email to owner
    try
    {
        var ownerUser = await db.Users.FirstOrDefaultAsync(u => u.Id == bill.UserId);
        var requesterUser = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);

        if (ownerUser is not null && requesterUser is not null && !string.IsNullOrWhiteSpace(ownerUser.Email))
        {
            var webAppUrl = config["AppLinks:WebAppUrl"] ?? string.Empty;
            var reviewUrl = string.IsNullOrWhiteSpace(webAppUrl)
                ? string.Empty
                : $"{webAppUrl.TrimEnd('/')}/Bills/Calendar";

            var reviewLinkHtml = string.IsNullOrWhiteSpace(reviewUrl)
                ? string.Empty
                : $"<p><a href=\"{reviewUrl}\">Review payment requests</a></p>";

            var html = $@"
                <h2>Payment approval request</h2>
                <p><strong>{requesterUser.Username}</strong> requested approval to mark a shared bill as paid.</p>
                <p><strong>Bill:</strong> {bill.BillName}</p>
                <p><strong>Amount:</strong> {bill.Amount:C}</p>
                <p><strong>Due Date:</strong> {bill.Date:MMMM dd, yyyy}</p>
                {reviewLinkHtml}
            ";

            await emailSender.SendAsync(ownerUser.Email, $"Payment approval request for {bill.BillName}", html);
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to send payment approval email for bill {BillId}", bill.Id);
    }

    return Results.Ok(new { message = "Payment approval request sent to bill owner" });
})
.RequireAuthorization()
.WithName("RequestBillPaymentApproval");

// GET /bills/payment-approval-requests/pending-owner - Pending approval requests for current owner
app.MapGet("/bills/payment-approval-requests/pending-owner", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var requests = await db.BillPaymentApprovalRequests
        .Where(r => r.OwnerUserId == userId && !r.Approved && !r.Rejected)
        .Include(r => r.Bill)
        .Include(r => r.RequesterUser)
        .OrderByDescending(r => r.RequestedAt)
        .Select(r => new
        {
            r.Id,
            r.BillId,
            BillName = r.Bill!.BillName,
            r.Bill.Amount,
            r.Bill.Date,
            RequesterUserId = r.RequesterUserId,
            RequesterUsername = r.RequesterUser!.Username,
            r.RequestedAt
        })
        .ToListAsync();

    return Results.Ok(requests);
})
.RequireAuthorization()
.WithName("GetPendingOwnerPaymentApprovalRequests");

// GET /bills/payment-approval-requests/my-pending - Pending requests sent by current user
app.MapGet("/bills/payment-approval-requests/my-pending", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var requests = await db.BillPaymentApprovalRequests
        .Where(r => r.RequesterUserId == userId && !r.Approved && !r.Rejected)
        .Include(r => r.Bill)
        .OrderByDescending(r => r.RequestedAt)
        .Select(r => new
        {
            r.Id,
            r.BillId,
            BillName = r.Bill!.BillName,
            r.RequestedAt
        })
        .ToListAsync();

    return Results.Ok(requests);
})
.RequireAuthorization()
.WithName("GetMyPendingPaymentApprovalRequests");

// POST /bills/payment-approval-requests/{requestId}/approve - Owner approves and marks bill paid
app.MapPost("/bills/payment-approval-requests/{requestId}/approve", async (string requestId, BillsDbContext db, ClaimsPrincipal user, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var ownerUsername = user.FindFirstValue(ClaimTypes.Name) ?? "Bill owner";

    var request = await db.BillPaymentApprovalRequests
        .Include(r => r.Bill)
        .Include(r => r.RequesterUser)
        .FirstOrDefaultAsync(r => r.Id == requestId && r.OwnerUserId == userId);

    if (request is null || request.Bill is null || request.RequesterUser is null)
    {
        return Results.NotFound(new { error = "Payment approval request not found" });
    }

    if (request.Approved)
    {
        return Results.BadRequest(new { error = "Request already approved" });
    }

    if (request.Rejected)
    {
        return Results.BadRequest(new { error = "Request already rejected" });
    }

    request.Approved = true;
    request.RespondedAt = DateTime.UtcNow;
    request.Bill.IsPaid = true;
    request.Bill.PaidDate = DateTime.UtcNow;

    await db.SaveChangesAsync();

    // Best-effort notification email to requester
    try
    {
        if (!string.IsNullOrWhiteSpace(request.RequesterUser.Email))
        {
            var webAppUrl = config["AppLinks:WebAppUrl"] ?? string.Empty;
            var reviewUrl = string.IsNullOrWhiteSpace(webAppUrl)
                ? string.Empty
                : $"{webAppUrl.TrimEnd('/')}/Bills/Calendar";

            var reviewLinkHtml = string.IsNullOrWhiteSpace(reviewUrl)
                ? string.Empty
                : $"<p><a href=\"{reviewUrl}\">View your bills</a></p>";

            var html = $@"
                <h2>Payment request approved</h2>
                <p><strong>{ownerUsername}</strong> approved your payment request.</p>
                <p><strong>Bill:</strong> {request.Bill.BillName}</p>
                <p><strong>Amount:</strong> {request.Bill.Amount:C}</p>
                {reviewLinkHtml}
            ";

            await emailSender.SendAsync(request.RequesterUser.Email, $"Payment request approved for {request.Bill.BillName}", html);
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to send payment-approval approval email for request {RequestId}", request.Id);
    }

    return Results.Ok(new { message = "Payment request approved and bill marked paid" });
})
.RequireAuthorization()
.WithName("ApproveBillPaymentRequest");

// POST /bills/payment-approval-requests/{requestId}/reject - Owner rejects payment request
app.MapPost("/bills/payment-approval-requests/{requestId}/reject", async (string requestId, BillsDbContext db, ClaimsPrincipal user, BillsApi.Services.IEmailSender emailSender, IConfiguration config, ILogger<Program> logger) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var ownerUsername = user.FindFirstValue(ClaimTypes.Name) ?? "Bill owner";

    var request = await db.BillPaymentApprovalRequests
        .Include(r => r.Bill)
        .Include(r => r.RequesterUser)
        .FirstOrDefaultAsync(r => r.Id == requestId && r.OwnerUserId == userId);

    if (request is null || request.Bill is null || request.RequesterUser is null)
    {
        return Results.NotFound(new { error = "Payment approval request not found" });
    }

    if (request.Approved)
    {
        return Results.BadRequest(new { error = "Request already approved" });
    }

    if (request.Rejected)
    {
        return Results.BadRequest(new { error = "Request already rejected" });
    }

    request.Rejected = true;
    request.RespondedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    // Best-effort notification email to requester
    try
    {
        if (!string.IsNullOrWhiteSpace(request.RequesterUser.Email))
        {
            var webAppUrl = config["AppLinks:WebAppUrl"] ?? string.Empty;
            var reviewUrl = string.IsNullOrWhiteSpace(webAppUrl)
                ? string.Empty
                : $"{webAppUrl.TrimEnd('/')}/Bills/Calendar";

            var reviewLinkHtml = string.IsNullOrWhiteSpace(reviewUrl)
                ? string.Empty
                : $"<p><a href=\"{reviewUrl}\">Review your shared bills</a></p>";

            var html = $@"
                <h2>Payment request rejected</h2>
                <p><strong>{ownerUsername}</strong> rejected your payment request.</p>
                <p><strong>Bill:</strong> {request.Bill.BillName}</p>
                <p><strong>Amount:</strong> {request.Bill.Amount:C}</p>
                {reviewLinkHtml}
            ";

            await emailSender.SendAsync(request.RequesterUser.Email, $"Payment request rejected for {request.Bill.BillName}", html);
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to send payment-approval rejection email for request {RequestId}", request.Id);
    }

    return Results.Ok(new { message = "Payment request rejected" });
})
.RequireAuthorization()
.WithName("RejectBillPaymentRequest");

// GET /bills/share-invitations/pending - Pending bill share invitations for current user
app.MapGet("/bills/share-invitations/pending", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var invitations = await db.BillShareInvitations
        .Where(i => i.ToUserId == userId && !i.Accepted && !i.Declined && i.ExpiresAt > DateTime.UtcNow)
        .Include(i => i.Bill)
        .Include(i => i.FromUser)
        .OrderByDescending(i => i.CreatedAt)
        .Select(i => new
        {
            i.Id,
            i.BillId,
            BillName = i.Bill!.BillName,
            i.Bill.Amount,
            i.Bill.Date,
            FromUserId = i.FromUserId,
            FromUsername = i.FromUser!.Username,
            i.ToEmail,
            i.CreatedAt,
            i.ExpiresAt
        })
        .ToListAsync();

    return Results.Ok(invitations);
})
.RequireAuthorization()
.WithName("GetPendingBillShareInvitations");

// POST /bills/share-invitations/accept - Accept an invitation token
app.MapPost("/bills/share-invitations/accept", async (BillShareInvitationActionRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(request.Token))
    {
        return Results.BadRequest(new { error = "Token is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(request.Token))).Replace("-", "").ToLowerInvariant();

    var invitation = await db.BillShareInvitations
        .Include(i => i.Bill)
        .FirstOrDefaultAsync(i => i.TokenHash == tokenHash && i.ToUserId == userId);

    if (invitation is null)
    {
        return Results.BadRequest(new { error = "Invalid invitation token" });
    }

    if (invitation.Accepted)
    {
        return Results.BadRequest(new { error = "Invitation was already accepted" });
    }

    if (invitation.Declined)
    {
        return Results.BadRequest(new { error = "Invitation was already declined" });
    }

    if (invitation.ExpiresAt <= DateTime.UtcNow)
    {
        return Results.BadRequest(new { error = "Invitation has expired" });
    }

    var existingShare = await db.BillShares
        .FirstOrDefaultAsync(s => s.BillId == invitation.BillId && s.SharedWithUserId == userId);

    if (existingShare is null)
    {
        var share = new BillShare
        {
            BillId = invitation.BillId,
            SharedByUserId = invitation.FromUserId,
            SharedWithUserId = invitation.ToUserId,
            SharedAt = DateTime.UtcNow
        };
        db.BillShares.Add(share);
    }

    invitation.Accepted = true;
    invitation.RespondedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Bill share accepted", invitation.BillId, BillName = invitation.Bill!.BillName });
})
.RequireAuthorization()
.WithName("AcceptBillShareInvitation");

// POST /bills/share-invitations/decline - Decline an invitation token
app.MapPost("/bills/share-invitations/decline", async (BillShareInvitationActionRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(request.Token))
    {
        return Results.BadRequest(new { error = "Token is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    using var sha = System.Security.Cryptography.SHA256.Create();
    var tokenHash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(request.Token))).Replace("-", "").ToLowerInvariant();

    var invitation = await db.BillShareInvitations
        .FirstOrDefaultAsync(i => i.TokenHash == tokenHash && i.ToUserId == userId);

    if (invitation is null)
    {
        return Results.BadRequest(new { error = "Invalid invitation token" });
    }

    if (invitation.Accepted)
    {
        return Results.BadRequest(new { error = "Invitation was already accepted" });
    }

    if (invitation.Declined)
    {
        return Results.BadRequest(new { error = "Invitation was already declined" });
    }

    invitation.Declined = true;
    invitation.RespondedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Bill share declined" });
})
.RequireAuthorization()
.WithName("DeclineBillShareInvitation");

// POST /bills/share-invitations/{invitationId}/accept - Accept an invitation by id
app.MapPost("/bills/share-invitations/{invitationId}/accept", async (string invitationId, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var invitation = await db.BillShareInvitations
        .Include(i => i.Bill)
        .FirstOrDefaultAsync(i => i.Id == invitationId && i.ToUserId == userId);

    if (invitation is null)
    {
        return Results.NotFound(new { error = "Invitation not found" });
    }

    if (invitation.Accepted)
    {
        return Results.BadRequest(new { error = "Invitation was already accepted" });
    }

    if (invitation.Declined)
    {
        return Results.BadRequest(new { error = "Invitation was already declined" });
    }

    if (invitation.ExpiresAt <= DateTime.UtcNow)
    {
        return Results.BadRequest(new { error = "Invitation has expired" });
    }

    var existingShare = await db.BillShares
        .FirstOrDefaultAsync(s => s.BillId == invitation.BillId && s.SharedWithUserId == userId);

    if (existingShare is null)
    {
        var share = new BillShare
        {
            BillId = invitation.BillId,
            SharedByUserId = invitation.FromUserId,
            SharedWithUserId = invitation.ToUserId,
            SharedAt = DateTime.UtcNow
        };
        db.BillShares.Add(share);
    }

    invitation.Accepted = true;
    invitation.RespondedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Bill share accepted", invitation.BillId, BillName = invitation.Bill!.BillName });
})
.RequireAuthorization()
.WithName("AcceptBillShareInvitationById");

// POST /bills/share-invitations/{invitationId}/decline - Decline an invitation by id
app.MapPost("/bills/share-invitations/{invitationId}/decline", async (string invitationId, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var invitation = await db.BillShareInvitations
        .FirstOrDefaultAsync(i => i.Id == invitationId && i.ToUserId == userId);

    if (invitation is null)
    {
        return Results.NotFound(new { error = "Invitation not found" });
    }

    if (invitation.Accepted)
    {
        return Results.BadRequest(new { error = "Invitation was already accepted" });
    }

    if (invitation.Declined)
    {
        return Results.BadRequest(new { error = "Invitation was already declined" });
    }

    invitation.Declined = true;
    invitation.RespondedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(new { message = "Bill share declined" });
})
.RequireAuthorization()
.WithName("DeclineBillShareInvitationById");

// POST /bills/{id}/share - Share a specific bill with another user by email
app.MapPost("/bills/{id}/share", async (int id, ShareBillRequest request, BillsDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(request.Email))
    {
        return Results.BadRequest(new { error = "Email is required" });
    }

    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var bill = await db.Bills.FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId);

    if (bill is null)
    {
        return Results.NotFound(new { error = "Bill not found or you are not the owner" });
    }

    var targetUser = await db.Users.FirstOrDefaultAsync(u => u.Email == request.Email);

    if (targetUser is null)
    {
        return Results.NotFound(new { error = "No user found with that email" });
    }

    if (targetUser.Id == userId)
    {
        return Results.BadRequest(new { error = "You cannot share a bill with yourself" });
    }

    // Check if already shared
    var existingShare = await db.BillShares
        .FirstOrDefaultAsync(s => s.BillId == id && s.SharedWithUserId == targetUser.Id);

    if (existingShare is not null)
    {
        return Results.BadRequest(new { error = "This bill is already shared with that user" });
    }

    var share = new BillShare
    {
        BillId = id,
        SharedByUserId = userId,
        SharedWithUserId = targetUser.Id,
        SharedAt = DateTime.UtcNow
    };

    db.BillShares.Add(share);
    await db.SaveChangesAsync();

    return Results.Ok(new { message = $"Bill shared with {targetUser.Username}" });
})
.RequireAuthorization()
.WithName("ShareBill");

// DELETE /bills/{id}/share/{email} - Unshare a bill from a user
app.MapDelete("/bills/{id}/share/{email}", async (int id, string email, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var bill = await db.Bills.FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId);

    if (bill is null)
    {
        return Results.NotFound(new { error = "Bill not found or you are not the owner" });
    }

    var targetUser = await db.Users.FirstOrDefaultAsync(u => u.Email == email);

    if (targetUser is null)
    {
        return Results.NotFound(new { error = "No user found with that email" });
    }

    var share = await db.BillShares
        .FirstOrDefaultAsync(s => s.BillId == id && s.SharedWithUserId == targetUser.Id);

    if (share is null)
    {
        return Results.NotFound(new { error = "This bill is not shared with that user" });
    }

    db.BillShares.Remove(share);
    await db.SaveChangesAsync();

    return Results.Ok(new { message = $"Bill unshared from {targetUser.Username}" });
})
.RequireAuthorization()
.WithName("UnshareBill");

// GET /bills/{id}/shares - List all users a bill is shared with
app.MapGet("/bills/{id}/shares", async (int id, BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var bill = await db.Bills.FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId);

    if (bill is null)
    {
        return Results.NotFound(new { error = "Bill not found or you are not the owner" });
    }

    var shares = await db.BillShares
        .Where(s => s.BillId == id)
        .Include(s => s.SharedWithUser)
        .Select(s => new
        {
            s.SharedWithUser!.Id,
            s.SharedWithUser.Username,
            s.SharedWithUser.Email,
            s.SharedAt
        })
        .ToListAsync();

    return Results.Ok(shares);
})
.RequireAuthorization()
.WithName("GetBillShares");

// GET /bills/shared-with-me - Get only bills others have shared with the current user
app.MapGet("/bills/shared-with-me", async (BillsDbContext db, ClaimsPrincipal user) =>
{
    var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    var sharedBills = await db.BillShares
        .Where(s => s.SharedWithUserId == userId)
        .Include(s => s.Bill)
        .Include(s => s.SharedByUser)
        .Select(s => new
        {
            s.Bill!.Id,
            s.Bill.BillName,
            s.Bill.Amount,
            s.Bill.Date,
            s.Bill.AmountOverMinimum,
            s.Bill.IsPaid,
            s.Bill.PaidDate,
            SharedBy = s.SharedByUser!.Username,
            s.SharedAt
        })
        .ToListAsync();

    return Results.Ok(sharedBills);
})
.RequireAuthorization()
.WithName("GetBillsSharedWithMe");

app.Run();

// Helper methods - must be BEFORE the type declaration
static string GenerateAccessToken(User user, IConfigurationSection jwtSettings, string secretKey)
{
    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
    var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    
    var claims = new[]
    {
        new Claim(ClaimTypes.NameIdentifier, user.Id),
        new Claim(ClaimTypes.Name, user.Username)
    };

    var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
        issuer: jwtSettings["Issuer"],
        audience: jwtSettings["Audience"],
        claims: claims,
        expires: DateTime.UtcNow.AddMinutes(15),
        signingCredentials: credentials
    );

    return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
}

static async Task<RefreshToken> GenerateRefreshTokenAsync(string userId, BillsDbContext db)
{
    var refreshToken = new RefreshToken
    {
        Id = Guid.NewGuid().ToString(),
        Token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(64)),
        UserId = userId,
        ExpiresAt = DateTime.UtcNow.AddDays(7),
        CreatedAt = DateTime.UtcNow,
        IsRevoked = false
    };

    db.RefreshTokens.Add(refreshToken);
    await db.SaveChangesAsync();

    return refreshToken;
}

static string GetInvitationAcceptancePage(string householdName, string inviterUsername, string invitedEmail, string token, string googlePlayUrl, string appStoreUrl, string webAppUrl)
{
    return $@"
<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>Household Invitation</title>
    <style>
        body {{
            font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;
            background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
            display: flex;
            justify-content: center;
            align-items: center;
            min-height: 100vh;
            margin: 0;
            padding: 20px;
        }}
        .container {{
            background: white;
            border-radius: 10px;
            box-shadow: 0 10px 40px rgba(0,0,0,0.2);
            max-width: 500px;
            width: 100%;
            padding: 40px;
            text-align: center;
        }}
        h1 {{
            color: #333;
            margin-bottom: 20px;
        }}
        h2 {{
            color: #667eea;
            margin-bottom: 20px;
            font-size: 1.3em;
        }}
        p {{
            color: #666;
            line-height: 1.6;
            margin-bottom: 20px;
        }}
        .household-name {{
            font-weight: bold;
            color: #667eea;
            font-size: 1.2em;
        }}
        .form-container {{
            text-align: left;
        }}
        .form-group {{
            margin-bottom: 20px;
        }}
        label {{
            display: block;
            margin-bottom: 5px;
            color: #333;
            font-weight: 500;
        }}
        input {{
            width: 100%;
            padding: 12px;
            border: 1px solid #ddd;
            border-radius: 5px;
            font-size: 14px;
            box-sizing: border-box;
        }}
        input:focus {{
            outline: none;
            border-color: #667eea;
        }}
        .btn {{
            width: 100%;
            background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
            color: white;
            border: none;
            padding: 15px;
            font-size: 16px;
            border-radius: 5px;
            cursor: pointer;
            transition: transform 0.2s;
            margin-top: 10px;
        }}
        .btn:hover:not(:disabled) {{
            transform: scale(1.02);
        }}
        .btn:disabled {{
            opacity: 0.6;
            cursor: not-allowed;
        }}
        .message {{
            margin-top: 20px;
            padding: 15px;
            border-radius: 5px;
            display: none;
            text-align: center;
        }}
        .success {{
            background-color: #d4edda;
            color: #155724;
        }}
        .error {{
            background-color: #f8d7da;
            color: #721c24;
        }}
        .app-links {{
            margin-top: 20px;
            padding-top: 20px;
            border-top: 1px solid #e0e0e0;
        }}
        .app-link {{
            display: inline-block;
            margin: 10px 5px;
            padding: 10px 20px;
            background: #333;
            color: white;
            text-decoration: none;
            border-radius: 5px;
            font-size: 14px;
            transition: background 0.3s;
        }}
        .app-link:hover {{
            background: #555;
        }}
        .intro-section {{
            margin-bottom: 30px;
        }}
        .auth-section {{
            display: block;
        }}
        .success-section {{
            display: none;
        }}
    </style>
</head>
<body>
    <div class=""container"">
        <div class=""intro-section"">
            <h1>🏡 Household Invitation</h1>
            <p>{inviterUsername} has invited you to join</p>
            <p class=""household-name"">{householdName}</p>
            <p>By accepting, you'll be able to share and view bills together.</p>
        </div>

        <div class=""auth-section"" id=""authSection"">
            <h2>Please sign in with {invitedEmail} to accept</h2>
            
            <!-- Login Form -->
            <div class=""form-container active"">
                <form onsubmit=""handleLogin(event)"">
                    <div class=""form-group"">
                        <label for=""loginUsername"">Username</label>
                        <input type=""text"" id=""loginUsername"" required>
                    </div>
                    <div class=""form-group"">
                        <label for=""loginPassword"">Password</label>
                        <input type=""password"" id=""loginPassword"" required>
                    </div>
                    <button type=""submit"" class=""btn"" id=""loginBtn"">Sign In & Accept Invitation</button>
                </form>
                <p style=""margin-top: 20px; font-size: 0.9em; color: #999; text-align: center;"">
                    Don't have an account? <a href=""/"" style=""color: #667eea;"">Create one first</a>, then come back to this link.
                </p>
            </div>
        </div>

        <div class=""success-section"" id=""successSection"">
            <h2>✓ Success!</h2>
            <p id=""successMessage"">You've successfully joined {householdName}!</p>
            <p>Download the Bills Tracker app to manage your household bills:</p>
            <div class=""app-links"">
{(string.IsNullOrEmpty(appStoreUrl) ? "" : $@"                <a href=""{appStoreUrl}"" class=""app-link"" target=""_blank"" rel=""noopener noreferrer"">📱 Download on App Store</a>")}
{(string.IsNullOrEmpty(googlePlayUrl) ? "" : $@"                <a href=""{googlePlayUrl}"" class=""app-link"" target=""_blank"" rel=""noopener noreferrer"">🤖 Get it on Google Play</a>")}
            </div>
{(string.IsNullOrEmpty(webAppUrl) ? "" : $@"            <div style=""margin-top: 20px;"">
                <a href=""{webAppUrl}"" class=""btn"" style=""display: inline-block; width: auto; padding: 12px 30px; text-decoration: none;"">Go to Bills Tracker</a>
            </div>
            <p style=""margin-top: 15px; font-size: 0.9em; color: #999;"">
                You will be redirected automatically in <span id=""countdown"">5</span> seconds...
            </p>")}
        </div>

        <div id=""message"" class=""message""></div>
    </div>

    <script>
        const invitationToken = '{token}';
        let jwtToken = null;

        function showMessage(message, isError = false) {{
            const msgDiv = document.getElementById('message');
            msgDiv.className = 'message ' + (isError ? 'error' : 'success');
            msgDiv.style.display = 'block';
            msgDiv.textContent = message;
        }}

        function hideMessage() {{
            const msgDiv = document.getElementById('message');
            msgDiv.style.display = 'none';
        }}

        function showSuccess(householdName) {{
            document.getElementById('authSection').style.display = 'none';
            document.getElementById('successSection').style.display = 'block';

            var webAppUrl = '{webAppUrl}';
            if (webAppUrl) {{
                var seconds = 5;
                var countdownEl = document.getElementById('countdown');
                var interval = setInterval(function() {{
                    seconds--;
                    if (countdownEl) countdownEl.textContent = seconds;
                    if (seconds <= 0) {{
                        clearInterval(interval);
                        window.location.href = webAppUrl;
                    }}
                }}, 1000);
            }}
        }}

        async function handleLogin(event) {{
            event.preventDefault();
            const btn = document.getElementById('loginBtn');
            const username = document.getElementById('loginUsername').value;
            const password = document.getElementById('loginPassword').value;

            btn.disabled = true;
            btn.textContent = 'Signing in...';
            hideMessage();

            try {{
                // Step 1: Login
                const loginResponse = await fetch('./auth/login', {{
                    method: 'POST',
                    headers: {{ 'Content-Type': 'application/json' }},
                    body: JSON.stringify({{ username, password }})
                }});

                const loginData = await loginResponse.json();

                if (!loginResponse.ok) {{
                    showMessage('✗ ' + (loginData.error || 'Invalid username or password'), true);
                    btn.disabled = false;
                    btn.textContent = 'Sign In & Accept Invitation';
                    return;
                }}

                jwtToken = loginData.accessToken;

                // Step 2: Accept invitation
                await acceptInvitationWithToken();

            }} catch (error) {{
                showMessage('✗ Network error. Please try again.', true);
                btn.disabled = false;
                btn.textContent = 'Sign In & Accept Invitation';
            }}
        }}

        async function acceptInvitationWithToken() {{
            try {{
                const response = await fetch('./households/accept-invitation', {{
                    method: 'POST',
                    headers: {{
                        'Content-Type': 'application/json',
                        'Authorization': 'Bearer ' + jwtToken
                    }},
                    body: JSON.stringify({{ token: invitationToken }})
                }});

                const data = await response.json();

                if (response.ok) {{
                    showSuccess(data.householdName || '{householdName}');
                }} else {{
                    showMessage('✗ ' + (data.error || 'Failed to accept invitation'), true);
                    document.getElementById('loginBtn').disabled = false;
                    document.getElementById('loginBtn').textContent = 'Sign In & Accept Invitation';
                }}
            }} catch (error) {{
                showMessage('✗ Failed to accept invitation. Please try again.', true);
                document.getElementById('loginBtn').disabled = false;
                document.getElementById('loginBtn').textContent = 'Sign In & Accept Invitation';
            }}
        }}
    </script>
</body>
</html>";
}

static string GetInvitationErrorPage(string errorMessage)
{
    return $@"
<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>Invitation Error</title>
    <style>
        body {{
            font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;
            background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
            display: flex;
            justify-content: center;
            align-items: center;
            min-height: 100vh;
            margin: 0;
            padding: 20px;
        }}
        .container {{
            background: white;
            border-radius: 10px;
            box-shadow: 0 10px 40px rgba(0,0,0,0.2);
            max-width: 500px;
            padding: 40px;
            text-align: center;
        }}
        h1 {{
            color: #721c24;
            margin-bottom: 20px;
        }}
        p {{
            color: #666;
            line-height: 1.6;
        }}
    </style>
</head>
<body>
    <div class=""container"">
        <h1>⚠️ Invitation Error</h1>
        <p>{errorMessage}</p>
        <p>Please contact the person who sent you the invitation for a new link.</p>
    </div>
</body>
</html>";
}

// End of program

// Add these request record types at the bottom with other records
record CreateHouseholdRequest(string Name, bool ShareExistingBills);
record InviteRequest(string Email, bool ShareExistingBills);
