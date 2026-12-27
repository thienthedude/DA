using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class ScheduleUseCase(CareFlowDbContext db, TimeProvider clock) : IScheduleUseCase
{
    public async Task<IReadOnlyList<Specialty>> GetSpecialtiesAsync(CancellationToken ct = default)
    {
        var list = await db.Specialties.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
        return list.Select(s => s.ToDomain()).ToArray();
    }

    public async Task<IReadOnlyList<Doctor>> GetActiveDoctorsAsync(int? specialtyId = null, CancellationToken ct = default)
    {
        var q = db.Doctors.AsNoTracking().Where(d => d.IsActive);
        if (specialtyId.HasValue) q = q.Where(d => d.SpecialtyId == specialtyId.Value);
        var list = await q.OrderBy(d => d.SpecialtyId).ThenBy(d => d.Id).ToListAsync(ct);
        return list.Select(d => d.ToDomain()).ToArray();
    }

    public async Task<SuggestionResult> SuggestSlotsAsync(
        SearchCriteria criteria,
        int fallbackDays = 7,
        int maxFallbackSlots = 3,
        CancellationToken ct = default)
    {
        var nowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var doctors = await GetActiveDoctorsAsync(criteria.SpecialtyId, ct);
        if (doctors.Count == 0) return new SuggestionResult([], [], false);

        var doctorIds = criteria.DoctorId.HasValue
            ? doctors.Where(d => d.Id == criteria.DoctorId.Value).Select(d => d.Id).ToArray()
            : doctors.Select(d => d.Id).ToArray();
        if (doctorIds.Length == 0) return new SuggestionResult([], [], false);

        var windowStart = criteria.Day.ToDateTime(TimeOnly.MinValue);
        var windowEnd = criteria.Day.AddDays(fallbackDays + 1).ToDateTime(TimeOnly.MinValue);

        var shifts = (await db.Shifts.AsNoTracking()
            .Where(s => doctorIds.Contains(s.DoctorId) && s.Start >= windowStart && s.Start < windowEnd)
            .ToListAsync(ct)).Select(s => s.ToDomain()).ToArray();

        var visits = (await db.Visits.AsNoTracking()
            .Where(v => doctorIds.Contains(v.DoctorId) &&
                        v.Start >= windowStart && v.Start < windowEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
            .ToListAsync(ct)).Select(v => v.ToDomain()).ToArray();

        var blockouts = (await db.DoctorBlockouts.AsNoTracking()
            .Where(b => doctorIds.Contains(b.DoctorId) && b.End > windowStart && b.Start < windowEnd)
            .ToListAsync(ct)).Select(b => b.ToDomain()).ToArray();

        return SlotRanker.SuggestWithFallback(criteria, doctors, shifts, visits, nowVietnam, fallbackDays, maxFallbackSlots, blockouts);
    }

    public async Task<IReadOnlyList<DayAvailabilityBadge>> GetDayStripAvailabilityAsync(
        int specialtyId,
        int? doctorId,
        DateOnly startDay,
        int daysCount = 7,
        DaySession session = DaySession.All,
        CancellationToken ct = default)
    {
        var nowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var doctors = await GetActiveDoctorsAsync(specialtyId, ct);
        var doctorIds = doctorId.HasValue
            ? doctors.Where(d => d.Id == doctorId.Value).Select(d => d.Id).ToArray()
            : doctors.Select(d => d.Id).ToArray();

        if (doctorIds.Length == 0)
        {
            return Enumerable.Range(0, daysCount).Select(i => new DayAvailabilityBadge(startDay.AddDays(i), 0)).ToArray();
        }

        var windowStart = startDay.ToDateTime(TimeOnly.MinValue);
        var windowEnd = startDay.AddDays(daysCount).ToDateTime(TimeOnly.MinValue);

        var shifts = (await db.Shifts.AsNoTracking()
            .Where(s => doctorIds.Contains(s.DoctorId) && s.Start >= windowStart && s.Start < windowEnd)
            .ToListAsync(ct)).Select(s => s.ToDomain()).ToArray();

        var visits = (await db.Visits.AsNoTracking()
            .Where(v => doctorIds.Contains(v.DoctorId) &&
                        v.Start >= windowStart && v.Start < windowEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
            .ToListAsync(ct)).Select(v => v.ToDomain()).ToArray();

        var blockouts = (await db.DoctorBlockouts.AsNoTracking()
            .Where(b => doctorIds.Contains(b.DoctorId) && b.End > windowStart && b.Start < windowEnd)
            .ToListAsync(ct)).Select(b => b.ToDomain()).ToArray();

        var badges = new List<DayAvailabilityBadge>(daysCount);
        for (int i = 0; i < daysCount; i++)
        {
            var day = startDay.AddDays(i);
            var slots = SlotRanker.Suggest(new SearchCriteria(specialtyId, doctorId, day, new TimeOnly(9, 0), session), doctors, shifts, visits, nowVietnam, blockouts);
            badges.Add(new DayAvailabilityBadge(day, slots.Count));
        }

        return badges;
    }

    public async Task<IReadOnlyList<SpecialtySummaryBadge>> GetSpecialtySummariesAsync(
        DateOnly day,
        DaySession session = DaySession.All,
        CancellationToken ct = default)
    {
        var nowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var specialties = await db.Specialties.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
        var doctors = (await db.Doctors.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.Id).ToListAsync(ct))
            .Select(d => d.ToDomain()).ToArray();

        var dayStart = day.ToDateTime(TimeOnly.MinValue);
        var dayEnd = day.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var shifts = (await db.Shifts.AsNoTracking()
            .Where(s => s.Start >= dayStart && s.Start < dayEnd)
            .ToListAsync(ct)).Select(s => s.ToDomain()).ToArray();

        var visits = (await db.Visits.AsNoTracking()
            .Where(v => v.Start >= dayStart && v.Start < dayEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
            .ToListAsync(ct)).Select(v => v.ToDomain()).ToArray();

        var blockouts = (await db.DoctorBlockouts.AsNoTracking()
            .Where(b => b.End > dayStart && b.Start < dayEnd)
            .ToListAsync(ct)).Select(b => b.ToDomain()).ToArray();

        var result = new List<SpecialtySummaryBadge>(specialties.Count);
        foreach (var spec in specialties)
        {
            var specDoctors = doctors.Where(d => d.SpecialtyId == spec.Id).ToArray();
            var slots = specDoctors.Length > 0
                ? SlotRanker.Suggest(new SearchCriteria(spec.Id, null, day, new TimeOnly(9, 0), session), specDoctors, shifts, visits, nowVietnam, blockouts)
                : [];
            result.Add(new SpecialtySummaryBadge(spec.Id, spec.Name, spec.Code, specDoctors.Length, slots.Count));
        }
        return result;
    }

    public async Task<IReadOnlyList<PublicDoctorProfileDto>> GetPublicDoctorDirectoryAsync(
        int? specialtyId = null,
        string? q = null,
        CancellationToken ct = default)
    {
        var nowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(nowVietnam);
        var windowStart = today.ToDateTime(TimeOnly.MinValue);
        var windowEnd = today.AddDays(7).ToDateTime(TimeOnly.MinValue);

        var docQuery = db.Doctors.AsNoTracking().Include(d => d.Specialty).Where(d => d.IsActive);
        if (specialtyId.HasValue) docQuery = docQuery.Where(d => d.SpecialtyId == specialtyId.Value);
        var docEntities = await docQuery.OrderBy(d => d.SpecialtyId).ThenBy(d => d.Id).ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            docEntities = docEntities.Where(d =>
                d.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Specialty.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.ClinicRoom.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (docEntities.Count == 0) return [];

        var docIds = docEntities.Select(d => d.Id).ToArray();
        var shifts = (await db.Shifts.AsNoTracking()
            .Where(s => docIds.Contains(s.DoctorId) && s.Start >= windowStart && s.Start < windowEnd)
            .ToListAsync(ct)).Select(s => s.ToDomain()).ToArray();

        var visits = (await db.Visits.AsNoTracking()
            .Where(v => docIds.Contains(v.DoctorId) && v.Start >= windowStart && v.Start < windowEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
            .ToListAsync(ct)).Select(v => v.ToDomain()).ToArray();

        var blockouts = (await db.DoctorBlockouts.AsNoTracking()
            .Where(b => docIds.Contains(b.DoctorId) && b.End > windowStart && b.Start < windowEnd)
            .ToListAsync(ct)).Select(b => b.ToDomain()).ToArray();

        var list = new List<PublicDoctorProfileDto>(docEntities.Count);
        foreach (var d in docEntities)
        {
            var domainDoc = new[] { d.ToDomain() };
            int totalFree = 0;
            DateTime? earliest = null;
            for (int offset = 0; offset < 7; offset++)
            {
                var day = today.AddDays(offset);
                var daySlots = SlotRanker.Suggest(new SearchCriteria(d.SpecialtyId, d.Id, day, new TimeOnly(8, 0)), domainDoc, shifts, visits, nowVietnam, blockouts);
                totalFree += daySlots.Count;
                if (daySlots.Count > 0)
                {
                    var minDay = daySlots.Min(s => s.Start);
                    if (earliest is null || minDay < earliest.Value) earliest = minDay;
                }
            }

            list.Add(new PublicDoctorProfileDto(
                d.Id, d.SpecialtyId, d.Specialty.Name, d.Name, d.Title,
                d.YearsExperience, d.ClinicRoom, d.Bio, totalFree, earliest));
        }
        return list;
    }
}
