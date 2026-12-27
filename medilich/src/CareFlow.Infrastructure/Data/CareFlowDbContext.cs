using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.Data;

public sealed class CareFlowDbContext(DbContextOptions<CareFlowDbContext> options) : DbContext(options)
{
    public DbSet<SpecialtyEntity> Specialties => Set<SpecialtyEntity>();
    public DbSet<DoctorEntity> Doctors => Set<DoctorEntity>();
    public DbSet<PatientEntity> Patients => Set<PatientEntity>();
    public DbSet<AppRoleEntity> AppRoles => Set<AppRoleEntity>();
    public DbSet<AppUserEntity> AppUsers => Set<AppUserEntity>();
    public DbSet<ShiftEntity> Shifts => Set<ShiftEntity>();
    public DbSet<VisitEntity> Visits => Set<VisitEntity>();
    public DbSet<AuditLogEntity> AuditLogs => Set<AuditLogEntity>();
    public DbSet<SeedHistoryEntity> SeedHistory => Set<SeedHistoryEntity>();
    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();
    public DbSet<WaitlistEntryEntity> WaitlistEntries => Set<WaitlistEntryEntity>();
    public DbSet<DoctorBlockoutEntity> DoctorBlockouts => Set<DoctorBlockoutEntity>();
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (Database.IsSqlServer())
        {
            modelBuilder.HasDefaultSchema("careflow");
        }

        modelBuilder.Entity<SpecialtyEntity>(e =>
        {
            e.ToTable("Specialty");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Code).HasMaxLength(32).IsRequired();
            e.Property(x => x.Description).HasMaxLength(400).IsRequired();
            e.Property(x => x.IconKey).HasMaxLength(40).IsRequired();
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken().IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<DoctorEntity>(e =>
        {
            e.ToTable("Doctor");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Title).HasMaxLength(80).IsRequired();
            e.Property(x => x.ClinicRoom).HasMaxLength(40).IsRequired();
            e.Property(x => x.Bio).HasMaxLength(500).IsRequired();
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken().IsRequired();
            e.HasOne(x => x.Specialty).WithMany(s => s.Doctors).HasForeignKey(x => x.SpecialtyId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SpecialtyId, x.Id });
        });

        modelBuilder.Entity<PatientEntity>(e =>
        {
            e.ToTable("Patient");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Gender).HasMaxLength(20).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(24).IsRequired();
            e.Property(x => x.Email).HasMaxLength(150).IsRequired();
            e.Property(x => x.Address).HasMaxLength(250).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(500).IsRequired();
            e.Property(x => x.Relationship).HasMaxLength(40).IsRequired();
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken().IsRequired();
            e.HasIndex(x => x.GuardianUserId);
        });

        modelBuilder.Entity<AppRoleEntity>(e =>
        {
            e.ToTable("AppRole");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(20).IsUnicode(false);
        });

        modelBuilder.Entity<AppUserEntity>(e =>
        {
            e.ToTable("AppUser");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(100).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
            e.Property(x => x.FullName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Email).HasMaxLength(150).IsRequired();
            e.Property(x => x.RoleCode).HasMaxLength(20).IsUnicode(false).IsRequired();
            e.Property(x => x.AuthSubject).HasMaxLength(256);
            e.HasIndex(x => x.UserName).IsUnique();
            e.HasIndex(x => x.DoctorId).IsUnique();
            e.HasIndex(x => x.PatientId).IsUnique();
            e.HasIndex(x => x.AuthSubject).IsUnique();

            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleCode).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Doctor).WithOne(d => d.UserAccount).HasForeignKey<AppUserEntity>(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Patient).WithOne(p => p.UserAccount).HasForeignKey<AppUserEntity>(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShiftEntity>(e =>
        {
            e.ToTable("Shift");
            e.HasKey(x => x.Id);
            e.Property(x => x.ClinicRoom).HasMaxLength(40).IsRequired();
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken().IsRequired();
            e.HasAlternateKey(x => new { x.Id, x.DoctorId });
            e.HasOne(x => x.Doctor).WithMany(d => d.Shifts).HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.DoctorId, x.Start });
        });

        modelBuilder.Entity<VisitEntity>(e =>
        {
            e.ToTable("Visit");
            e.HasKey(x => x.Id);
            e.Property(x => x.BookingCode).HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(400).IsRequired();
            e.Property(x => x.CancelReason).HasMaxLength(400);
            e.Property(x => x.RatingComment).HasMaxLength(300);
            e.Property(x => x.Diagnosis).HasMaxLength(1000);
            e.Property(x => x.DoctorAdvice).HasMaxLength(2000);
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken().IsRequired();

            e.HasOne(x => x.Patient).WithMany(p => p.Visits).HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Doctor).WithMany(d => d.Visits).HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Shift).WithMany(s => s.Visits).HasForeignKey(x => new { x.ShiftId, x.DoctorId }).HasPrincipalKey(s => new { s.Id, s.DoctorId }).OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(x => new { x.DoctorId, x.Start });
            e.HasIndex(x => new { x.PatientId, x.Start });
            e.HasIndex(x => x.BookingCode).IsUnique();
        });

        modelBuilder.Entity<AuditLogEntity>(e =>
        {
            e.ToTable("AuditLog");
            e.HasKey(x => x.Id);
            e.Property(x => x.ActorUserName).HasMaxLength(100).IsRequired();
            e.Property(x => x.ActorRole).HasMaxLength(20).IsUnicode(false).IsRequired();
            e.Property(x => x.Action).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(40).IsRequired();
            e.Property(x => x.EntityRef).HasMaxLength(64).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.OccurredAtUtc);
        });

        modelBuilder.Entity<SeedHistoryEntity>(e =>
        {
            e.ToTable("SeedHistory");
            e.HasKey(x => x.SeedName);
            e.Property(x => x.SeedName).HasMaxLength(64).IsUnicode(false);
        });

        modelBuilder.Entity<NotificationEntity>(e =>
        {
            e.ToTable("Notification");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(160).IsRequired();
            e.Property(x => x.Body).HasMaxLength(500).IsRequired();
            e.Property(x => x.LinkUrl).HasMaxLength(260);
            e.Property(x => x.Category).HasMaxLength(24).IsUnicode(false).IsRequired();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAtUtc });
        });

        modelBuilder.Entity<WaitlistEntryEntity>(e =>
        {
            e.ToTable("WaitlistEntry");
            e.HasKey(x => x.Id);
            e.Property(x => x.PreferredSession).HasMaxLength(16).IsUnicode(false).IsRequired();
            e.Property(x => x.Status).HasMaxLength(16).IsUnicode(false).IsRequired();
            e.HasOne(x => x.Patient).WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Specialty).WithMany().HasForeignKey(x => x.SpecialtyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Doctor).WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SpecialtyId, x.TargetDay, x.Status });
            e.HasIndex(x => new { x.PatientId, x.TargetDay });
        });

        modelBuilder.Entity<DoctorBlockoutEntity>(e =>
        {
            e.ToTable("DoctorBlockout");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.Doctor).WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.DoctorId, x.Start });
        });

        modelBuilder.Entity<OutboxMessageEntity>(e =>
        {
            e.ToTable("OutboxMessage");
            e.HasKey(x => x.Id);
            e.Property(x => x.Channel).HasMaxLength(16).IsUnicode(false).IsRequired();
            e.Property(x => x.RecipientAddress).HasMaxLength(160).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            e.Property(x => x.Body).HasMaxLength(1000).IsRequired();
            e.Property(x => x.ReminderType).HasMaxLength(24).IsUnicode(false).IsRequired();
            e.Property(x => x.Status).HasMaxLength(24).IsUnicode(false).IsRequired();
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => new { x.VisitId, x.ReminderType }).IsUnique();
        });
    }
}
