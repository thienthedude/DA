namespace CareFlow.Domain;

public enum VisitStatus
{
    Pending = 0,
    Confirmed = 1,
    Cancelled = 2,
    InProgress = 3,
    Completed = 4,
    NoShow = 5
}

public enum UserRole
{
    Admin = 0,
    Doctor = 1,
    Patient = 2,
    Receptionist = 3
}

public enum DaySession
{
    All,
    Morning,
    Afternoon
}

public enum SchedulingMode
{
    Balanced,
    ClosestTime,
    LeastBusy,
    Earliest
}

public sealed record Specialty(
    int Id,
    string Name,
    string Code = "",
    string Description = "",
    string IconKey = "stethoscope");

public sealed record Doctor(
    int Id,
    int SpecialtyId,
    string Name,
    string Title = "Bác sĩ chuyên khoa",
    int YearsExperience = 5,
    string ClinicRoom = "P.101");

public sealed record Shift(
    int DoctorId,
    DateTime Start,
    DateTime End,
    int DurationMinutes,
    int Id = 0,
    string ClinicRoom = "");

public sealed record Visit(
    int DoctorId,
    DateTime Start,
    DateTime End,
    VisitStatus Status,
    int Id = 0,
    int PatientId = 0);

public sealed record DoctorBlockout(
    int DoctorId,
    DateTime Start,
    DateTime End,
    string Reason = "",
    int Id = 0);

public sealed record SearchCriteria(
    int SpecialtyId,
    int? DoctorId,
    DateOnly Day,
    TimeOnly PreferredTime,
    DaySession Session = DaySession.All,
    SchedulingMode Mode = SchedulingMode.Balanced);

public sealed record ScoreBreakdown(
    int TimeProximityScore,
    int LoadBalanceScore,
    int ConvenienceScore,
    int DoctorFreeSlots,
    int DoctorTotalSlots);

public sealed record Slot(
    int DoctorId,
    string DoctorName,
    DateTime Start,
    DateTime End,
    int DistanceMinutes,
    string Reason,
    int MatchScore = 100,
    int ShiftId = 0,
    string DoctorTitle = "",
    string ClinicRoom = "",
    IReadOnlyList<string>? Highlights = null,
    ScoreBreakdown? Breakdown = null)
{
    public bool Equals(Slot? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return DoctorId == other.DoctorId
            && string.Equals(DoctorName, other.DoctorName, StringComparison.Ordinal)
            && Start == other.Start
            && End == other.End
            && DistanceMinutes == other.DistanceMinutes
            && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
            && MatchScore == other.MatchScore
            && ShiftId == other.ShiftId
            && string.Equals(DoctorTitle, other.DoctorTitle, StringComparison.Ordinal)
            && string.Equals(ClinicRoom, other.ClinicRoom, StringComparison.Ordinal)
            && Equals(Breakdown, other.Breakdown)
            && (Highlights is null && other.Highlights is null
                || (Highlights is not null && other.Highlights is not null
                    && Highlights.SequenceEqual(other.Highlights, StringComparer.Ordinal)));
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(DoctorId);
        hash.Add(DoctorName, StringComparer.Ordinal);
        hash.Add(Start);
        hash.Add(End);
        hash.Add(DistanceMinutes);
        hash.Add(Reason, StringComparer.Ordinal);
        hash.Add(MatchScore);
        hash.Add(ShiftId);
        hash.Add(DoctorTitle, StringComparer.Ordinal);
        hash.Add(ClinicRoom, StringComparer.Ordinal);
        hash.Add(Breakdown);
        if (Highlights is not null)
        {
            foreach (var h in Highlights) hash.Add(h, StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }
}

public sealed record SuggestionResult(
    IReadOnlyList<Slot> Slots,
    IReadOnlyList<Slot> FallbackSlots,
    bool UsedFallback);
