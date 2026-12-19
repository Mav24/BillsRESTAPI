using BillsApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsApi.Data;

/// <summary>
/// Database context for the Bills API.
/// </summary>
public class BillsDbContext : DbContext
{
    public BillsDbContext(DbContextOptions<BillsDbContext> options) : base(options)
    {
    }

    /// <summary>
    /// The Bills table.
    /// </summary>
    public DbSet<Bill> Bills => Set<Bill>();

    /// <summary>
    /// The Users table.
    /// </summary>
    public DbSet<User> Users => Set<User>();

    /// <summary>
    /// The RefreshTokens table.
    /// </summary>
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    
    /// <summary>
    /// The PasswordResetTokens table.
    /// </summary>
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    /// <summary>
    /// The Households table.
    /// </summary>
    public DbSet<Household> Households => Set<Household>();

    /// <summary>
    /// The HouseholdInvitations table.
    /// </summary>
    public DbSet<HouseholdInvitation> HouseholdInvitations => Set<HouseholdInvitation>();

    /// <summary>
    /// The BillShares table.
    /// </summary>
    public DbSet<BillShare> BillShares => Set<BillShare>();

    /// <summary>
    /// The BillShareInvitations table.
    /// </summary>
    public DbSet<BillShareInvitation> BillShareInvitations => Set<BillShareInvitation>();

    /// <summary>
    /// The BillPaymentApprovalRequests table.
    /// </summary>
    public DbSet<BillPaymentApprovalRequest> BillPaymentApprovalRequests => Set<BillPaymentApprovalRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bill>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.HouseholdId); // Index for household queries
            entity.Property(e => e.BillName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.AmountOverMinimum).HasColumnType("decimal(18,2)");
            
            // Relationship with Household
            entity.HasOne(e => e.Household)
                  .WithMany(h => h.Bills)
                  .HasForeignKey(e => e.HouseholdId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Username).IsRequired().HasMaxLength(100);
            entity.HasIndex(e => e.Username).IsUnique();
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.PasswordHash).IsRequired();
            entity.HasIndex(e => e.HouseholdId); // Index for household queries

            // Relationship with Household
            entity.HasOne(e => e.Household)
                  .WithMany(h => h.Members)
                  .HasForeignKey(e => e.HouseholdId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Household>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.OwnerUserId).HasMaxLength(450);
            entity.HasIndex(e => e.OwnerUserId);
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Token).IsRequired().HasMaxLength(256);
            entity.HasIndex(e => e.Token).IsUnique();
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(128);
            entity.Property(e => e.ExpiresAt).IsRequired();
            entity.Property(e => e.Used).HasDefaultValue(false);
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BillShare>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.BillId, e.SharedWithUserId }).IsUnique();
            entity.HasIndex(e => e.SharedWithUserId);
            entity.Property(e => e.SharedByUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.SharedWithUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.SharedAt).IsRequired();

            entity.HasOne(e => e.Bill)
                  .WithMany(b => b.Shares)
                  .HasForeignKey(e => e.BillId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.SharedByUser)
                  .WithMany()
                  .HasForeignKey(e => e.SharedByUserId)
                  .OnDelete(DeleteBehavior.NoAction);

            entity.HasOne(e => e.SharedWithUser)
                  .WithMany()
                  .HasForeignKey(e => e.SharedWithUserId)
                  .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<BillShareInvitation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(450);
            entity.Property(e => e.FromUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.ToUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.ToEmail).IsRequired().HasMaxLength(256);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(128);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.ExpiresAt).IsRequired();
            entity.Property(e => e.Accepted).HasDefaultValue(false);
            entity.Property(e => e.Declined).HasDefaultValue(false);

            entity.HasIndex(e => e.TokenHash).IsUnique();
            entity.HasIndex(e => e.ToUserId);
            entity.HasIndex(e => new { e.BillId, e.ToUserId, e.Accepted, e.Declined });

            entity.HasOne(e => e.Bill)
                  .WithMany()
                  .HasForeignKey(e => e.BillId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.FromUser)
                  .WithMany()
                  .HasForeignKey(e => e.FromUserId)
                  .OnDelete(DeleteBehavior.NoAction);

            entity.HasOne(e => e.ToUser)
                  .WithMany()
                  .HasForeignKey(e => e.ToUserId)
                  .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<BillPaymentApprovalRequest>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(450);
            entity.Property(e => e.OwnerUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.RequesterUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.RequestedAt).IsRequired();
            entity.Property(e => e.Approved).HasDefaultValue(false);
            entity.Property(e => e.Rejected).HasDefaultValue(false);

            entity.HasIndex(e => e.OwnerUserId);
            entity.HasIndex(e => e.RequesterUserId);
            entity.HasIndex(e => new { e.BillId, e.RequesterUserId, e.Approved, e.Rejected });

            entity.HasOne(e => e.Bill)
                  .WithMany()
                  .HasForeignKey(e => e.BillId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.OwnerUser)
                  .WithMany()
                  .HasForeignKey(e => e.OwnerUserId)
                  .OnDelete(DeleteBehavior.NoAction);

            entity.HasOne(e => e.RequesterUser)
                  .WithMany()
                  .HasForeignKey(e => e.RequesterUserId)
                  .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<HouseholdInvitation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(128);
            entity.Property(e => e.InvitedByUserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.ExpiresAt).IsRequired();
            entity.Property(e => e.Accepted).HasDefaultValue(false);
            entity.Property(e => e.ShareInviterBills).HasDefaultValue(false);
            entity.HasIndex(e => e.Email);
            entity.HasIndex(e => e.HouseholdId);
            
            entity.HasOne(e => e.Household)
                  .WithMany()
                  .HasForeignKey(e => e.HouseholdId)
                  .OnDelete(DeleteBehavior.Cascade);
            
            entity.HasOne(e => e.InvitedByUser)
                  .WithMany()
                  .HasForeignKey(e => e.InvitedByUserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
