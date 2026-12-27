using System.Globalization;
using System.Text;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class AnalyticsUseCase(CareFlowDbContext db, TimeProvider clock) : IAnalyticsUseCase
{
    public async Task<DashboardAnalyticsDto> GetDashboardAsync(
        DateOnly fromDay,
        DateOnly toDay,
        int? specialtyId = null,
        CancellationToken ct = default)
    {
        if (toDay < fromDay) (fromDay, toDay) = (toDay, fromDay);

        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var endDt = toDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var specialties = await db.Specialties.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
        var doctorsQuery = db.Doctors.AsNoTracking().Include(d => d.Specialty).AsQueryable();
        if (specialtyId.HasValue) doctorsQuery = doctorsQuery.Where(d => d.SpecialtyId == specialtyId.Value);
        var doctors = await doctorsQuery.OrderBy(d => d.Id).ToListAsync(ct);
        var doctorIds = doctors.Select(d => d.Id).ToHashSet();

        var shifts = await db.Shifts.AsNoTracking()
            .Where(s => s.Start >= startDt && s.Start < endDt && doctorIds.Contains(s.DoctorId)).ToListAsync(ct);
        var visits = await db.Visits.AsNoTracking()
            .Where(v => v.Start >= startDt && v.Start < endDt && doctorIds.Contains(v.DoctorId)).ToListAsync(ct);

        int totalPatients = await db.Patients.CountAsync(ct);
        int totalDoctors = await db.Doctors.CountAsync(d => d.IsActive, ct);

        int pending = visits.Count(v => v.Status == VisitStatus.Pending);
        int confirmed = visits.Count(v => v.Status == VisitStatus.Confirmed);
        int inProgress = visits.Count(v => v.Status == VisitStatus.InProgress);
        int completed = visits.Count(v => v.Status == VisitStatus.Completed);
        int noShow = visits.Count(v => v.Status == VisitStatus.NoShow);
        int cancelled = visits.Count(v => v.Status == VisitStatus.Cancelled);
        int totalVisits = visits.Count;

        int totalCapacity = shifts.Sum(s => s.DurationMinutes > 0 ? (int)((s.End - s.Start).TotalMinutes / s.DurationMinutes) : 0);
        int activeBooked = pending + confirmed + inProgress + completed;
        double utilization = totalCapacity > 0 ? Math.Round(100.0 * activeBooked / totalCapacity, 1) : 0.0;
        double cancelRate = totalVisits > 0 ? Math.Round(100.0 * cancelled / totalVisits, 1) : 0.0;
        double avgScore = totalVisits > 0 ? Math.Round(visits.Average(v => v.MatchScore), 1) : 0.0;

        var visitByDay = visits.GroupBy(v => DateOnly.FromDateTime(v.Start)).ToDictionary(g => g.Key, g => g.ToList());
        var dailyTrend = new List<DailyVisitStat>();
        for (var d = fromDay; d <= toDay; d = d.AddDays(1))
        {
            if (visitByDay.TryGetValue(d, out var dayList))
            {
                dailyTrend.Add(new DailyVisitStat(d,
                    dayList.Count(x => x.Status == VisitStatus.Pending),
                    dayList.Count(x => x.Status == VisitStatus.Confirmed),
                    dayList.Count(x => x.Status == VisitStatus.Cancelled),
                    dayList.Count(x => x.Status == VisitStatus.Completed),
                    dayList.Count(x => x.Status == VisitStatus.NoShow),
                    dayList.Count(x => x.Status == VisitStatus.InProgress)));
            }
            else
            {
                dailyTrend.Add(new DailyVisitStat(d, 0, 0, 0, 0, 0, 0));
            }
        }

        var doctorSpecMap = doctors.ToDictionary(d => d.Id, d => d.SpecialtyId);
        var bySpecialty = specialties
            .Where(s => !specialtyId.HasValue || s.Id == specialtyId.Value)
            .Select(s =>
            {
                var sv = visits.Where(v => doctorSpecMap.TryGetValue(v.DoctorId, out var sid) && sid == s.Id).ToList();
                return new SpecialtyStat(s.Id, s.Name, sv.Count,
                    sv.Count(x => x.Status == VisitStatus.Confirmed),
                    sv.Count(x => x.Status == VisitStatus.Pending),
                    sv.Count(x => x.Status == VisitStatus.Cancelled));
            })
            .OrderByDescending(x => x.Total)
            .ToArray();

        var doctorPerf = doctors.Select(d =>
        {
            var docShifts = shifts.Where(s => s.DoctorId == d.Id).ToList();
            var docVisits = visits.Where(v => v.DoctorId == d.Id).ToList();
            int cap = docShifts.Sum(s => s.DurationMinutes > 0 ? (int)((s.End - s.Start).TotalMinutes / s.DurationMinutes) : 0);
            int act = docVisits.Count(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress or VisitStatus.Completed);
            int conf = docVisits.Count(v => v.Status == VisitStatus.Confirmed);
            int canc = docVisits.Count(v => v.Status == VisitStatus.Cancelled);
            double util = cap > 0 ? Math.Round(100.0 * act / cap, 1) : 0.0;
            return new DoctorPerformanceStat(d.Id, d.Name, d.Specialty.Name, docShifts.Count, cap, act, conf, canc, util);
        }).OrderByDescending(x => x.ActiveVisits).ThenByDescending(x => x.UtilizationPercent).ToArray();

        var ratedVisits = visits.Where(v => v.Rating is >= 1 and <= 5).ToList();
        double avgRating = ratedVisits.Count > 0 ? Math.Round(ratedVisits.Average(v => v.Rating!.Value), 1) : 0.0;

        var activeForHeat = visits.Where(v => v.Status != VisitStatus.Cancelled && v.Status != VisitStatus.NoShow).ToList();
        var heatLookup = activeForHeat
            .GroupBy(v => ((int)v.Start.DayOfWeek, v.Start.Hour))
            .ToDictionary(g => g.Key, g => g.Count());
        var heatmap = new List<HeatmapCellDto>(7 * 11);
        for (int dow = 0; dow <= 6; dow++)
        {
            for (int hour = 7; hour <= 17; hour++)
            {
                heatLookup.TryGetValue((dow, hour), out int cnt);
                heatmap.Add(new HeatmapCellDto(dow, hour, cnt));
            }
        }

        return new DashboardAnalyticsDto(
            fromDay, toDay, BookingPolicy.ToVietnamNow(clock.GetUtcNow()),
            totalVisits, pending, confirmed, cancelled,
            totalPatients, totalDoctors, specialties.Count, shifts.Count,
            utilization, cancelRate, avgScore,
            dailyTrend, bySpecialty, doctorPerf,
            avgRating, ratedVisits.Count, heatmap,
            completed, noShow, inProgress);
    }

    public async Task<byte[]> ExportVisitsCsvAsync(DateOnly fromDay, DateOnly toDay, int? specialtyId = null, CancellationToken ct = default)
    {
        if (toDay < fromDay) (fromDay, toDay) = (toDay, fromDay);
        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var endDt = toDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var query = db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Where(v => v.Start >= startDt && v.Start < endDt);

        if (specialtyId.HasValue) query = query.Where(v => v.Doctor.SpecialtyId == specialtyId.Value);

        var rows = await query.OrderBy(v => v.Start).ThenBy(v => v.Id).ToListAsync(ct);
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;

        sb.AppendLine("MaLichHen,NgayKham,GioBatDau,GioKetThuc,ChuyenKhoa,BacSi,BenhNhan,SoDienThoai,TrangThai,DiemGoiY,DatLucUTC7,CapNhatLucUTC7,LyDoKham,LyDoHuy,Chẩn đoán");
        foreach (var v in rows)
        {
            var createdVn = BookingPolicy.ToVietnamTime(v.CreatedAtUtc);
            var updatedVn = BookingPolicy.ToVietnamTime(v.UpdatedAtUtc);
            sb.Append(Csv(v.BookingCode)).Append(',')
              .Append(Csv(v.Start.ToString("yyyy-MM-dd", inv))).Append(',')
              .Append(Csv(v.Start.ToString("HH:mm", inv))).Append(',')
              .Append(Csv(v.End.ToString("HH:mm", inv))).Append(',')
              .Append(Csv(v.Doctor.Specialty.Name)).Append(',')
              .Append(Csv(v.Doctor.Name)).Append(',')
              .Append(Csv(v.Patient.Name)).Append(',')
              .Append(Csv(v.Patient.Phone)).Append(',')
              .Append(Csv(FormatStatusVi(v.Status))).Append(',')
              .Append(v.MatchScore).Append(',')
              .Append(Csv(createdVn.ToString("yyyy-MM-dd HH:mm:ss", inv))).Append(',')
              .Append(Csv(updatedVn.ToString("yyyy-MM-dd HH:mm:ss", inv))).Append(',')
              .Append(Csv(v.Reason)).Append(',')
              .Append(Csv(v.CancelReason ?? "")).Append(',')
              .AppendLine(Csv(v.Diagnosis ?? ""));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    private static string FormatStatusVi(VisitStatus status) => status switch
    {
        VisitStatus.Pending => "Chờ xác nhận",
        VisitStatus.Confirmed => "Đã xác nhận",
        VisitStatus.InProgress => "Đang khám",
        VisitStatus.Completed => "Đã hoàn tất",
        VisitStatus.NoShow => "Vắng mặt",
        VisitStatus.Cancelled => "Đã hủy",
        _ => status.ToString()
    };

    private static string Csv(string value) => $"\"{(value ?? "").Replace("\"", "\"\"")}\"";
}

public sealed class AuditLogUseCase(CareFlowDbContext db) : IAuditLogUseCase
{
    public async Task<IReadOnlyList<AuditLogDto>> GetRecentLogsAsync(int take = 80, string? entityType = null, string? q = null, CancellationToken ct = default)
    {
        var query = db.AuditLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(entityType) && entityType != "all")
            query = query.Where(x => x.EntityType == entityType);

        var limit = Math.Clamp(take, 10, 300);
        var hasSearch = !string.IsNullOrWhiteSpace(q);
        var rows = await query.OrderByDescending(x => x.OccurredAtUtc).ThenByDescending(x => x.Id)
            .Take(hasSearch ? 1500 : limit).ToListAsync(ct);

        if (hasSearch)
        {
            var term = q!.Trim();
            rows = rows.Where(x =>
                x.ActorUserName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.EntityRef.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.Action.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList();
        }

        return rows.Select(x => new AuditLogDto(
            x.Id, BookingPolicy.ToVietnamTime(x.OccurredAtUtc),
            x.ActorUserName, x.ActorRole, x.Action, x.EntityType, x.EntityRef, x.Summary)).ToArray();
    }
}
