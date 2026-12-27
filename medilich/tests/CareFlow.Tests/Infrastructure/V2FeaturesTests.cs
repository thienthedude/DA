using System.Collections.Concurrent;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.Realtime;
using CareFlow.Domain;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using CareFlow.Infrastructure.UseCases;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CareFlow.Tests.Infrastructure;

public sealed class V2FeaturesTests
{
    private sealed class FixedClock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }

    private sealed class CapturingNotifier : IRealtimeNotifier
    {
        public ConcurrentBag<ScheduleChangedEvent> ScheduleEvents { get; } = [];
        public ConcurrentBag<UserNotificationEvent> UserEvents { get; } = [];
        public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default) { ScheduleEvents.Add(evt); return Task.CompletedTask; }
        public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default) { UserEvents.Add(evt); return Task.CompletedTask; }
        public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task<(string DbPath, DbContextOptions<CareFlowDbContext> Options, FixedClock Clock, KeyedAsyncLock Lock, CapturingNotifier Notifier)> CreateDbAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-v2-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero)); // 07:00 UTC+7
        var keyedLock = new KeyedAsyncLock();
        var notifier = new CapturingNotifier();

        await using var db = new CareFlowDbContext(options);
        var seeder = new DatabaseSeeder(db, new PasswordHasher<AppUserEntity>(), clock);
        await seeder.EnsureCreatedAndSeedAsync(true);
        return (dbPath, options, clock, keyedLock, notifier);
    }

    private static void Cleanup(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
    }

    [Fact]
    public void Domain_OfflineQrSvg_And_CalendarIcs_ProduceValidStandardsCompliantOutput()
    {
        var svg = OfflineQrSvgGenerator.GenerateSvg("CAREFLOW|CF-20261210-0001|2026-12-10 09:00|P.101", 180);
        Assert.StartsWith("<svg ", svg);
        Assert.EndsWith("</svg>", svg);
        Assert.Contains("viewBox=", svg);
        Assert.Contains("<path ", svg);

        var ics = CalendarIcsBuilder.BuildAppointmentIcs(
            "CF-20261210-0001",
            new DateTime(2026, 12, 10, 9, 0, 0),
            new DateTime(2026, 12, 10, 9, 30, 0),
            "BS. Nguyễn Minh An", "Nội tổng quát", "P.101", "Nguyễn Minh Anh", "Khám định kỳ",
            new DateTimeOffset(2026, 12, 9, 1, 0, 0, TimeSpan.Zero));

        Assert.Contains("BEGIN:VCALENDAR", ics);
        Assert.Contains("TZID:Asia/Ho_Chi_Minh", ics);
        Assert.Contains("DTSTART;TZID=Asia/Ho_Chi_Minh:20261210T090000", ics);
        Assert.Contains("TRIGGER:-PT30M", ics);
        Assert.Contains("END:VCALENDAR", ics);
    }

    [Fact]
    public void Domain_SessionFilter_And_Blockouts_FilterSlotsDeterministically()
    {
        var day = new DateOnly(2026, 12, 12);
        var docs = new[] { new Doctor(1, 1, "BS. Test") };
        var shifts = new[]
        {
            new Shift(1, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(10, 0)), 30, 1),
            new Shift(1, day.ToDateTime(new TimeOnly(13, 30)), day.ToDateTime(new TimeOnly(15, 30)), 30, 2)
        };
        var blockouts = new[]
        {
            new DoctorBlockout(1, day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(9, 30)), "Họp khoa", 1)
        };

        var morning = SlotRanker.Suggest(new SearchCriteria(1, 1, day, new TimeOnly(8, 0), DaySession.Morning), docs, shifts, [], day.ToDateTime(new TimeOnly(7, 0)), blockouts);
        Assert.Equal(2, morning.Count); // 08:00 and 09:30 remain; 08:30 & 09:00 blocked
        Assert.All(morning, s => Assert.True(s.Start.Hour < 12));
        Assert.DoesNotContain(morning, s => s.Start.Hour == 8 && s.Start.Minute == 30);

        var afternoon = SlotRanker.Suggest(new SearchCriteria(1, 1, day, new TimeOnly(14, 0), DaySession.Afternoon), docs, shifts, [], day.ToDateTime(new TimeOnly(7, 0)), blockouts);
        Assert.Equal(4, afternoon.Count);
        Assert.All(afternoon, s => Assert.True(s.Start.Hour >= 12));
    }

    [Fact]
    public async Task SmartWaitlist_CancelBooking_AutomaticallyNotifiesMatchingPatientInRealTime()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.Include(d => d.Specialty).FirstAsync();
            var pats = await db.Patients.Include(p => p.UserAccount).Take(2).ToListAsync();
            var day = new DateOnly(2026, 12, 20);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(10, 0)), DurationMinutes = 30, ClinicRoom = "P.101" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var notifUc = new NotificationUseCase(db, notifier, clock);
            var waitlistUc = new WaitlistUseCase(db, notifUc, clock);
            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock, notifUc, waitlistUc);

            var p1Actor = new ActorContext(pats[0].UserAccount!.Id, pats[0].UserAccount!.UserName, pats[0].Name, UserRole.Patient, PatientId: pats[0].Id);
            var p2Actor = new ActorContext(pats[1].UserAccount!.Id, pats[1].UserAccount!.UserName, pats[1].Name, UserRole.Patient, PatientId: pats[1].Id);

            // Patient 1 books 08:30
            var book = await bookingUc.CreateBookingAsync(p1Actor, new(pats[0].Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(8, 30)), "Test"));
            Assert.True(book.Success);

            // Patient 2 joins morning waitlist for that doctor & day
            var join = await waitlistUc.JoinAsync(p2Actor, new(doc.SpecialtyId, doc.Id, day, DaySession.Morning));
            Assert.True(join.Success);

            // Patient 1 cancels -> Waitlist automatically notifies Patient 2!
            var cancel = await bookingUc.CancelBookingAsync(p1Actor, book.Value!.Id, "Bận đột xuất");
            Assert.True(cancel.Success);

            var p2Waitlist = await waitlistUc.GetMineAsync(p2Actor);
            Assert.Single(p2Waitlist);
            Assert.Equal("Notified", p2Waitlist[0].Status);

            var p2Notifs = await notifUc.GetForUserAsync(p2Actor);
            Assert.Contains(p2Notifs, n => n.Title.Contains("Hàng chờ"));
            Assert.Contains(notifier.UserEvents, e => e.UserId == p2Actor.UserId);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task Blockout_EnforcesBR05Protection_WhenActiveBookingOverlaps()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.Include(d => d.UserAccount).FirstAsync();
            var pat = await db.Patients.Include(p => p.UserAccount).FirstAsync();
            var day = new DateOnly(2026, 12, 22);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(12, 0)), DurationMinutes = 30, ClinicRoom = "P.101" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var docActor = new ActorContext(doc.UserAccount!.Id, doc.UserAccount!.UserName, doc.Name, UserRole.Doctor, DoctorId: doc.Id);
            var patActor = new ActorContext(pat.UserAccount!.Id, pat.UserAccount!.UserName, pat.Name, UserRole.Patient, PatientId: pat.Id);

            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);
            var blockoutUc = new BlockoutUseCase(db, keyedLock, notifier, clock);

            var created = await bookingUc.CreateBookingAsync(patActor, new(pat.Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(9, 30)), day.ToDateTime(new TimeOnly(9, 0)), "Khám"));
            Assert.True(created.Success);

            // Overlapping blockout MUST be blocked by BR-05
            var blocked = await blockoutUc.CreateBlockoutAsync(docActor, new(doc.Id, day, new TimeOnly(8, 30), new TimeOnly(10, 0), "Họp"));
            Assert.False(blocked.Success);
            Assert.Equal(AppErrorCode.PolicyViolation, blocked.ErrorCode);

            // Non-overlapping blockout succeeds
            var okBlock = await blockoutUc.CreateBlockoutAsync(docActor, new(doc.Id, day, new TimeOnly(10, 0), new TimeOnly(11, 0), "Họp giao ban"));
            Assert.True(okBlock.Success);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task BatchConfirm_CheckIn_PublicLookup_Patient360_And_QuickSearch_WorkCorrectly()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.Include(d => d.UserAccount).FirstAsync();
            var pat = await db.Patients.Include(p => p.UserAccount).FirstAsync();
            var day = new DateOnly(2026, 12, 23);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(11, 0)), DurationMinutes = 30, ClinicRoom = "P.101" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var notifUc = new NotificationUseCase(db, notifier, clock);
            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock, notifUc);
            var adminUc = new ClinicAdminUseCase(db, keyedLock, new PasswordHasher<AppUserEntity>(), notifier, clock);
            var searchUc = new QuickSearchUseCase(db);

            var docActor = new ActorContext(doc.UserAccount!.Id, doc.UserAccount!.UserName, doc.Name, UserRole.Doctor, DoctorId: doc.Id);
            var patActor = new ActorContext(pat.UserAccount!.Id, pat.UserAccount!.UserName, pat.Name, UserRole.Patient, PatientId: pat.Id);
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            var b1 = await bookingUc.CreateBookingAsync(patActor, new(pat.Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(8, 0)), "Lịch 1"));
            Assert.True(b1.Success);

            // Batch confirm
            var batch = await bookingUc.BatchConfirmDoctorVisitsAsync(docActor, day);
            Assert.True(batch.Success);
            Assert.Equal(1, batch.Value!.ConfirmedCount);

            // Check-in
            var checkin = await bookingUc.CheckInVisitAsync(docActor, b1.Value!.Id);
            Assert.True(checkin.Success);

            // Public lookup (wrong last 4 digits fails, exact succeeds with masked name)
            var phoneLast4 = pat.Phone[^4..];
            var badLookup = await bookingUc.PublicLookupAsync(b1.Value.BookingCode, "9999");
            Assert.False(badLookup.Success);
            var goodLookup = await bookingUc.PublicLookupAsync(b1.Value.BookingCode, phoneLast4);
            Assert.True(goodLookup.Success);
            Assert.Contains("***", goodLookup.Value!.MaskedPatientName);
            Assert.NotNull(goodLookup.Value.CheckedInAtVietnam);

            // Patient 360
            var p360 = await adminUc.GetPatient360Async(pat.Id);
            Assert.True(p360.Success);
            Assert.True(p360.Value!.CheckedInCount >= 1);
            Assert.Contains(p360.Value.RecentVisits, v => v.BookingCode == b1.Value.BookingCode);

            // Quick Search Ctrl+K
            var adminHits = await searchUc.SearchAsync(adminActor, b1.Value.BookingCode);
            Assert.Contains(adminHits, h => h.Title.Contains(b1.Value.BookingCode));
        }
        finally { Cleanup(dbPath); }
    }
}
