using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CareFlow.Domain;

namespace CareFlow.Infrastructure.Data;

public sealed class SpecialtyEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public string IconKey { get; set; } = "stethoscope";
    [ConcurrencyCheck]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");

    public ICollection<DoctorEntity> Doctors { get; set; } = [];
    public Specialty ToDomain() => new(Id, Name, Code, Description, IconKey);
}

public sealed class DoctorEntity
{
    public int Id { get; set; }
    public int SpecialtyId { get; set; }
    public string Name { get; set; } = "";
    public string Title { get; set; } = "Bác sĩ chuyên khoa";
    public int YearsExperience { get; set; } = 5;
    public string ClinicRoom { get; set; } = "P.101";
    public string Bio { get; set; } = "";
    public bool IsActive { get; set; } = true;
    [ConcurrencyCheck]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");

    public SpecialtyEntity Specialty { get; set; } = null!;
    public ICollection<ShiftEntity> Shifts { get; set; } = [];
    public ICollection<VisitEntity> Visits { get; set; } = [];
    public AppUserEntity? UserAccount { get; set; }

    public Doctor ToDomain() => new(Id, SpecialtyId, Name, Title, YearsExperience, ClinicRoom);
}

public sealed class PatientEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public string Gender { get; set; } = "Khác";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Address { get; set; } = "";
    public string Notes { get; set; } = "";
    public int? GuardianUserId { get; set; }
    public string Relationship { get; set; } = "";
    [ConcurrencyCheck]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");

    public ICollection<VisitEntity> Visits { get; set; } = [];
    public AppUserEntity? UserAccount { get; set; }
}

public sealed class AppRoleEntity
{
    public string Code { get; set; } = "";
}

public sealed class AppUserEntity
{
    public int Id { get; set; }
    public string UserName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string RoleCode { get; set; } = "Patient";
    public int? DoctorId { get; set; }
    public int? PatientId { get; set; }
    public string? AuthSubject { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public AppRoleEntity Role { get; set; } = null!;
    public DoctorEntity? Doctor { get; set; }
    public PatientEntity? Patient { get; set; }

    [NotMapped]
    public UserRole RoleEnum => Enum.TryParse<UserRole>(RoleCode, out var r) ? r : UserRole.Patient;
}

public sealed class ShiftEntity
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public int DurationMinutes { get; set; }
    public string ClinicRoom { get; set; } = "";
    [ConcurrencyCheck]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");

    public DoctorEntity Doctor { get; set; } = null!;
    public ICollection<VisitEntity> Visits { get; set; } = [];

    public Shift ToDomain() => new(DoctorId, Start, End, DurationMinutes, Id, ClinicRoom);
}

public sealed class VisitEntity
{
    public int Id { get; set; }
    public string BookingCode { get; set; } = "";
    public int PatientId { get; set; }
    public int DoctorId { get; set; }
    public int ShiftId { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public DateTime PreferredAt { get; set; }
    public VisitStatus Status { get; set; } = VisitStatus.Pending;
    public string Reason { get; set; } = "";
    public string? CancelReason { get; set; }
    public int MatchScore { get; set; } = 100;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CheckedInAtUtc { get; set; }
    public int? QueueNumber { get; set; }
    public int? Rating { get; set; }
    public string? RatingComment { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? Diagnosis { get; set; }
    public string? DoctorAdvice { get; set; }
    public DateOnly? FollowUpDate { get; set; }
    [ConcurrencyCheck]
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");

    public PatientEntity Patient { get; set; } = null!;
    public DoctorEntity Doctor { get; set; } = null!;
    public ShiftEntity Shift { get; set; } = null!;

    public Visit ToDomain() => new(DoctorId, Start, End, Status, Id, PatientId);
}

public sealed class AuditLogEntity
{
    public int Id { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public int? ActorUserId { get; set; }
    public string ActorUserName { get; set; } = "";
    public string ActorRole { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityRef { get; set; } = "";
    public string Summary { get; set; } = "";
}

public sealed class SeedHistoryEntity
{
    public string SeedName { get; set; } = "";
    public DateTime AppliedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class NotificationEntity
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? LinkUrl { get; set; }
    public string Category { get; set; } = "info";
    public bool IsRead { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public AppUserEntity User { get; set; } = null!;
}

public sealed class WaitlistEntryEntity
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public int SpecialtyId { get; set; }
    public int? DoctorId { get; set; }
    public DateOnly TargetDay { get; set; }
    public string PreferredSession { get; set; } = "All";
    public string Status { get; set; } = "Waiting";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? NotifiedAtUtc { get; set; }

    public PatientEntity Patient { get; set; } = null!;
    public SpecialtyEntity Specialty { get; set; } = null!;
    public DoctorEntity? Doctor { get; set; }
}

public sealed class DoctorBlockoutEntity
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public string Reason { get; set; } = "";
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DoctorEntity Doctor { get; set; } = null!;
    public DoctorBlockout ToDomain() => new(DoctorId, Start, End, Reason, Id);
}

public sealed class OutboxMessageEntity
{
    public int Id { get; set; }
    public int? VisitId { get; set; }
    public int? RecipientUserId { get; set; }
    public string Channel { get; set; } = "Email";
    public string RecipientAddress { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string ReminderType { get; set; } = "Manual";
    public string Status { get; set; } = "Delivered";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
