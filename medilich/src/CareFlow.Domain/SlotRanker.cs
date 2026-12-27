using System.Globalization;

namespace CareFlow.Domain;

public static class SlotRanker
{
    private const double MaxTimePenaltyMinutes = 240.0;
    private const int MaxTimeScore = 75;
    private const int MaxLoadScore = 15;

    public static IReadOnlyList<Slot> Suggest(
        SearchCriteria criteria,
        IReadOnlyList<Doctor> doctors,
        IReadOnlyList<Shift> shifts,
        IReadOnlyList<Visit> visits,
        DateTime now,
        IReadOnlyList<DoctorBlockout>? blockouts = null)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        ArgumentNullException.ThrowIfNull(doctors);
        ArgumentNullException.ThrowIfNull(shifts);
        ArgumentNullException.ThrowIfNull(visits);

        var matchedDoctors = doctors
            .Where(d => d.SpecialtyId == criteria.SpecialtyId &&
                        (criteria.DoctorId is null || d.Id == criteria.DoctorId))
            .GroupBy(d => d.Id)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(d => d.Name, StringComparer.Ordinal).First());

        if (matchedDoctors.Count == 0) return [];

        var reservations = visits
            .Where(v => v.End > v.Start && BookingPolicy.IsActiveBookingStatus(v.Status))
            .ToLookup(v => v.DoctorId);

        var blockoutLookup = (blockouts ?? [])
            .Where(b => b.End > b.Start)
            .ToLookup(b => b.DoctorId);

        var dayShifts = shifts
            .Where(s => matchedDoctors.ContainsKey(s.DoctorId) &&
                        s.DurationMinutes > 0 &&
                        s.End > s.Start &&
                        DateOnly.FromDateTime(s.Start) == criteria.Day &&
                        DateOnly.FromDateTime(s.End) == criteria.Day)
            .OrderBy(s => s.DoctorId)
            .ThenBy(s => s.Start)
            .ThenBy(s => s.End)
            .ThenBy(s => s.DurationMinutes)
            .ThenBy(s => s.Id)
            .ToArray();

        var doctorGridStats = new Dictionary<int, (int FreeSlots, int TotalSlots)>();
        foreach (var docId in matchedDoctors.Keys)
        {
            var booked = reservations[docId];
            var docBlockouts = blockoutLookup[docId];
            var allGrid = new HashSet<(DateTime Start, DateTime End)>();
            var freeCount = 0;

            foreach (var shift in dayShifts.Where(s => s.DoctorId == docId))
            {
                var duration = TimeSpan.FromMinutes(shift.DurationMinutes);
                for (var start = shift.Start; shift.End - start >= duration; start += duration)
                {
                    var end = start + duration;
                    if (!allGrid.Add((start, end))) continue;
                    if (!booked.Any(visit => start < visit.End && visit.Start < end)
                        && !docBlockouts.Any(b => start < b.End && b.Start < end))
                    {
                        freeCount++;
                    }
                }
            }

            doctorGridStats[docId] = (freeCount, allGrid.Count);
        }

        var preferred = criteria.Day.ToDateTime(criteria.PreferredTime);
        var preferredPeriod = GetDayPeriod(criteria.PreferredTime);
        var seen = new HashSet<(int DoctorId, DateTime Start, DateTime End)>();
        var available = new List<Slot>();

        var (maxTimeWeight, maxLoadWeight, maxConvWeight) = GetWeights(criteria.Mode);
        var earliestCandidateStart = dayShifts.Length > 0 ? dayShifts.Min(s => s.Start) : preferred;

        foreach (var shift in dayShifts)
        {
            var doctor = matchedDoctors[shift.DoctorId];
            var duration = TimeSpan.FromMinutes(shift.DurationMinutes);
            var booked = reservations[shift.DoctorId];
            var docBlockouts = blockoutLookup[shift.DoctorId];
            var (freeSlots, totalSlots) = doctorGridStats[shift.DoctorId];
            var freeRatio = totalSlots > 0 ? (double)freeSlots / totalSlots : 1.0;
            var loadScore = (int)Math.Round(maxLoadWeight * freeRatio, MidpointRounding.AwayFromZero);

            for (var start = shift.Start; shift.End - start >= duration; start += duration)
            {
                var end = start + duration;
                if (start < now || !MatchesSession(start, criteria.Session) || !seen.Add((shift.DoctorId, start, end)) ||
                    booked.Any(visit => start < visit.End && visit.Start < end) ||
                    docBlockouts.Any(b => start < b.End && b.Start < end))
                {
                    continue;
                }

                var exactDiff = (start - preferred).Duration();
                var exactDiffMinutes = exactDiff.TotalMinutes;
                var minutes = (int)(exactDiff.Ticks / TimeSpan.TicksPerMinute);

                int timeScore;
                if (criteria.Mode == SchedulingMode.Earliest)
                {
                    var fromEarliestMin = Math.Max(0.0, (start - earliestCandidateStart).TotalMinutes);
                    timeScore = (int)Math.Round(
                        maxTimeWeight * Math.Max(0.0, 1.0 - fromEarliestMin / 480.0),
                        MidpointRounding.AwayFromZero);
                }
                else
                {
                    timeScore = (int)Math.Round(
                        maxTimeWeight * Math.Max(0.0, 1.0 - exactDiffMinutes / MaxTimePenaltyMinutes),
                        MidpointRounding.AwayFromZero);
                }

                var slotPeriod = GetDayPeriod(TimeOnly.FromDateTime(start));
                var convenienceScore = ComputeConvenienceScore(slotPeriod, preferredPeriod, exactDiffMinutes, maxConvWeight);
                var matchScore = Math.Clamp(timeScore + loadScore + convenienceScore, 0, 100);

                var timeReason = BuildTimeReason(start, preferred, minutes);
                var highlights = BuildHighlights(start, preferred, minutes, slotPeriod, preferredPeriod, freeRatio, freeSlots, totalSlots);
                var room = !string.IsNullOrWhiteSpace(shift.ClinicRoom) ? shift.ClinicRoom : doctor.ClinicRoom;

                available.Add(new Slot(
                    DoctorId: shift.DoctorId,
                    DoctorName: doctor.Name,
                    Start: start,
                    End: end,
                    DistanceMinutes: minutes,
                    Reason: timeReason,
                    MatchScore: matchScore,
                    ShiftId: shift.Id,
                    DoctorTitle: doctor.Title,
                    ClinicRoom: room,
                    Highlights: highlights,
                    Breakdown: new ScoreBreakdown(timeScore, loadScore, convenienceScore, freeSlots, totalSlots)));
            }
        }

        if (criteria.Mode == SchedulingMode.Earliest)
        {
            return available
                .OrderBy(slot => slot.Start)
                .ThenByDescending(slot => slot.MatchScore)
                .ThenBy(slot => slot.DoctorId)
                .ThenBy(slot => slot.End)
                .ToArray();
        }

        return available
            .OrderByDescending(slot => slot.MatchScore)
            .ThenBy(slot => (slot.Start - preferred).Duration())
            .ThenBy(slot => slot.Start)
            .ThenBy(slot => slot.DoctorId)
            .ThenBy(slot => slot.End)
            .ToArray();
    }

    public static SuggestionResult SuggestWithFallback(
        SearchCriteria criteria,
        IReadOnlyList<Doctor> doctors,
        IReadOnlyList<Shift> shifts,
        IReadOnlyList<Visit> visits,
        DateTime now,
        int fallbackDays = 7,
        int maxFallbackSlots = 3,
        IReadOnlyList<DoctorBlockout>? blockouts = null)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var primary = Suggest(criteria, doctors, shifts, visits, now, blockouts);
        if (primary.Count > 0 || fallbackDays <= 0 || maxFallbackSlots <= 0)
        {
            return new SuggestionResult(primary, [], false);
        }

        var fallbacks = new List<(int DayOffset, Slot Slot)>();
        var inv = CultureInfo.InvariantCulture;

        for (int offset = 1; offset <= fallbackDays; offset++)
        {
            var nextDay = criteria.Day.AddDays(offset);
            var nextSlots = Suggest(criteria with { Day = nextDay }, doctors, shifts, visits, now, blockouts);
            foreach (var slot in nextSlots)
            {
                var labeledReason = $"Gợi ý ngày gần nhất (+{offset} ngày · {nextDay.ToString("dd/MM", inv)}): {slot.Reason}";
                var nextHighlights = new List<string> { $"Ngày {nextDay.ToString("dd/MM", inv)} (+{offset} ngày)" };
                if (slot.Highlights is not null) nextHighlights.AddRange(slot.Highlights);
                fallbacks.Add((offset, slot with { Reason = labeledReason, Highlights = nextHighlights }));
            }

            if (fallbacks.Count >= maxFallbackSlots) break;
        }

        var rankedFallbacks = fallbacks
            .OrderBy(item => item.DayOffset)
            .ThenByDescending(item => item.Slot.MatchScore)
            .ThenBy(item => item.Slot.DistanceMinutes)
            .ThenBy(item => item.Slot.Start)
            .ThenBy(item => item.Slot.DoctorId)
            .Take(maxFallbackSlots)
            .Select(item => item.Slot)
            .ToArray();

        return new SuggestionResult([], rankedFallbacks, rankedFallbacks.Length > 0);
    }

    private static string BuildTimeReason(DateTime start, DateTime preferred, int minutes)
    {
        if (start == preferred) return "Đúng giờ bạn mong muốn.";
        if (minutes == 0) return "Cách giờ bạn mong muốn chưa đến một phút.";
        return $"{(start < preferred ? "Sớm" : "Muộn")} hơn giờ bạn mong muốn {minutes} phút.";
    }

    private static IReadOnlyList<string> BuildHighlights(
        DateTime start, DateTime preferred, int minutes, DayPeriod slotPeriod, DayPeriod preferredPeriod,
        double freeRatio, int freeSlots, int totalSlots)
    {
        var tags = new List<string>(3);
        if (start == preferred) tags.Add("Khớp chính xác giờ mong muốn");
        else if (minutes <= 30) tags.Add($"Lệch chỉ {minutes} phút");
        else if (slotPeriod == preferredPeriod) tags.Add($"Cùng {PeriodLabel(slotPeriod)}");

        if (totalSlots > 0)
        {
            var pct = (int)Math.Round(freeRatio * 100);
            if (freeRatio >= 0.7) tags.Add($"Bác sĩ ít tải ({freeSlots}/{totalSlots} khung trống)");
            else if (freeRatio >= 0.4) tags.Add($"Còn {pct}% khung trống trong ngày");
            else tags.Add("Sắp kín lịch trong ngày");
        }
        return tags;
    }

    private static (int TimeWeight, int LoadWeight, int ConvWeight) GetWeights(SchedulingMode mode) => mode switch
    {
        SchedulingMode.ClosestTime => (85, 10, 5),
        SchedulingMode.LeastBusy => (45, 45, 10),
        SchedulingMode.Earliest => (70, 20, 10),
        _ => (MaxTimeScore, MaxLoadScore, 10)
    };

    private static int ComputeConvenienceScore(DayPeriod slotPeriod, DayPeriod preferredPeriod, double exactDiffMinutes, int maxWeight)
    {
        double factor = slotPeriod == preferredPeriod
            ? (exactDiffMinutes <= 60.0 ? 1.0 : 0.7)
            : (exactDiffMinutes <= 120.0 ? 0.5 : 0.2);
        return (int)Math.Round(maxWeight * factor, MidpointRounding.AwayFromZero);
    }

    private static bool MatchesSession(DateTime start, DaySession session) => session switch
    {
        DaySession.Morning => start.Hour < 12,
        DaySession.Afternoon => start.Hour >= 12,
        _ => true
    };

    private enum DayPeriod { Morning, Afternoon, Evening }
    private static DayPeriod GetDayPeriod(TimeOnly time) =>
        time.Hour < 12 ? DayPeriod.Morning : time.Hour < 18 ? DayPeriod.Afternoon : DayPeriod.Evening;
    private static string PeriodLabel(DayPeriod period) => period switch
    {
        DayPeriod.Morning => "buổi sáng",
        DayPeriod.Afternoon => "buổi chiều",
        _ => "buổi tối"
    };
}
