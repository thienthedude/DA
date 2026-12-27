using System.Collections.Concurrent;
using System.Text;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.Realtime;
using CareFlow.Domain;
using CareFlow.Infrastructure;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using CareFlow.Infrastructure.Security;
using CareFlow.Infrastructure.UseCases;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CareFlow.Tests.Infrastructure;

public sealed class V3FeaturesTests
{
    private sealed class MutableClock(DateTimeOffset utc) : TimeProvider
    {
        private DateTimeOffset _utc = utc;
        public override DateTimeOffset GetUtcNow() => _utc;
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private sealed class CapturingNotifier : IRealtimeNotifier
    {
        public ConcurrentBag<ScheduleChangedEvent> ScheduleEvents { get; } = [];
        public ConcurrentBag<UserNotificationEvent> UserEvents { get; } = [];
        public ConcurrentBag<QueueChangedEvent> QueueEvents { get; } = [];
        public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default) { ScheduleEvents.Add(evt); return Task.CompletedTask; }
        public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default) { UserEvents.Add(evt); return Task.CompletedTask; }
        public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default) { QueueEvents.Add(evt); return Task.CompletedTask; }
    }

    private static async Task<(string DbPath, DbContextOptions<CareFlowDbContext> Options, MutableClock Clock, KeyedAsyncLock Lock, CapturingNotifier Notifier)> CreateDbAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-v3-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)); // 08:00 UTC+7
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
    public void Domain_SchedulingModes_QrParser_And_QueueEngine_BehaveDeterministically()
    {
        // TicketQrParser
        Assert.Equal("CF-20261210-1234", TicketQrParser.ExtractBookingCode("cf-20261210-1234"));
        Assert.Equal("CF-20261210-9876", TicketQrParser.ExtractBookingCode("CAREFLOW|CF-20261210-9876|2026-12-10 09:00|P.101"));
        Assert.Null(TicketQrParser.ExtractBookingCode("INVALID-TEXT"));

        // QueueEngine
        Assert.Equal(1, QueueEngine.ComputeNextQueueNumber([]));
        Assert.Equal(4, QueueEngine.ComputeNextQueueNumber([1, 2, 3]));
        Assert.Equal(45, QueueEngine.EstimateWaitMinutes(3, 15));
        Assert.Equal("Nguyễn *** Anh", QueueEngine.MaskPatientName("Nguyễn Minh Anh"));

        // 4 SchedulingModes comparison: Doc 1 is busy (3/4 booked) with 09:00 free; Doc 2 is empty (0/4 booked) with 09:30 free
        var day = new DateOnly(2026, 12, 15);
        var docs = new[] { new Doctor(1, 1, "BS. Bận"), new Doctor(2, 1, "BS. Rảnh") };
        var shifts = new[]
        {
            new Shift(1, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(10, 0)), 30, 1),
            new Shift(2, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(10, 0)), 30, 2)
        };
        var visits = new[]
        {
            new Visit(1, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(8, 30)), VisitStatus.Confirmed),
            new Visit(1, day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(9, 0)), VisitStatus.Confirmed),
            new Visit(1, day.ToDateTime(new TimeOnly(9, 30)), day.ToDateTime(new TimeOnly(10, 0)), VisitStatus.Confirmed),
            new Visit(2, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(9, 30)), VisitStatus.Confirmed)
        };
        var now = day.ToDateTime(new TimeOnly(7, 0));

        var closest = SlotRanker.Suggest(new SearchCriteria(1, null, day, new TimeOnly(9, 0), DaySession.All, SchedulingMode.ClosestTime), docs, shifts, visits, now);
        Assert.Equal(1, closest[0].DoctorId); // Exact 09:00 wins on ClosestTime

        var leastBusy = SlotRanker.Suggest(new SearchCriteria(1, null, day, new TimeOnly(9, 0), DaySession.All, SchedulingMode.LeastBusy), docs, shifts, visits, now);
        Assert.Equal(2, leastBusy[0].DoctorId); // Less-busy Doc 2 wins on LeastBusy (45/45/10)

        var earliest = SlotRanker.Suggest(new SearchCriteria(1, null, day, new TimeOnly(9, 30), DaySession.All, SchedulingMode.Earliest), docs, shifts, visits, now);
        Assert.Equal(new TimeOnly(8, 0), TimeOnly.FromDateTime(earliest[0].Start)); // Earliest slot always #1
    }

    [Fact]
    public async Task QueueUseCase_CheckInByQr_AssignsSequentialNumbers_AndPopulatesLiveBoard()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.FirstAsync();
            var pats = await db.Patients.Include(p => p.UserAccount).Take(2).ToListAsync();
            var day = new DateOnly(2026, 12, 24);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(11, 0)), DurationMinutes = 30, ClinicRoom = "P.305" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);
            var queueUc = new QueueUseCase(db, keyedLock, notifier, clock);
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            var v1 = await bookingUc.CreateBookingAsync(adminActor, new(pats[0].Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(8, 0)), "K1", 100, true));
            var v2 = await bookingUc.CreateBookingAsync(adminActor, new(pats[1].Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(8, 30)), "K2", 100, true));
            Assert.True(v1.Success && v2.Success);

            // Check in via QR payload string
            var r1 = await queueUc.CheckInByCodeAsync(adminActor, $"CAREFLOW|{v1.Value!.BookingCode}|2026-12-24 08:00|P.305");
            Assert.True(r1.Success);
            Assert.Equal(1, r1.Value!.QueueNumber);
            Assert.False(r1.Value.AlreadyCheckedIn);

            // Re-scan same code is idempotent (keeps #01)
            var r1Again = await queueUc.CheckInByCodeAsync(adminActor, v1.Value.BookingCode);
            Assert.True(r1Again.Success);
            Assert.Equal(1, r1Again.Value!.QueueNumber);
            Assert.True(r1Again.Value.AlreadyCheckedIn);

            // Second patient gets #02
            var r2 = await queueUc.CheckInByCodeAsync(adminActor, v2.Value!.BookingCode);
            Assert.True(r2.Success);
            Assert.Equal(2, r2.Value!.QueueNumber);
            Assert.Equal(2, notifier.QueueEvents.Count);

            var board = await queueUc.GetLiveQueueBoardAsync(day);
            var roomBoard = Assert.Single(board, b => b.ClinicRoom == "P.305");
            Assert.NotNull(roomBoard.CurrentServing);
            Assert.Equal(1, roomBoard.CurrentServing!.QueueNumber);
            Assert.Single(roomBoard.WaitingList);
            Assert.Equal(2, roomBoard.WaitingList[0].QueueNumber);
            Assert.Equal(30, roomBoard.WaitingList[0].EstimatedWaitMinutes);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task OutboxUseCase_RunDueReminders_IsStrictlyIdempotent()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.FirstAsync();
            var pat = await db.Patients.Include(p => p.UserAccount).FirstAsync();
            // Clock is 2026-12-10 08:00 UTC+7
            var today = new DateOnly(2026, 12, 10);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = today.ToDateTime(new TimeOnly(9, 0)), End = today.ToDateTime(new TimeOnly(18, 0)), DurationMinutes = 30, ClinicRoom = "P.109" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);
            var notifUc = new NotificationUseCase(db, notifier, clock);
            var outboxUc = new OutboxUseCase(db, notifUc, clock);
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            // 09:30 -> within 2h window; 17:00 -> within 24h window (>2h)
            await bookingUc.CreateBookingAsync(adminActor, new(pat.Id, doc.Id, shift.Id, today.ToDateTime(new TimeOnly(9, 30)), today.ToDateTime(new TimeOnly(10, 0)), today.ToDateTime(new TimeOnly(9, 30)), "2h"));
            await bookingUc.CreateBookingAsync(adminActor, new(pat.Id, doc.Id, shift.Id, today.ToDateTime(new TimeOnly(17, 0)), today.ToDateTime(new TimeOnly(17, 30)), today.ToDateTime(new TimeOnly(17, 0)), "24h"));

            var firstRun = await outboxUc.RunDueRemindersAsync();
            Assert.True(firstRun.RemindersSent2h >= 1);
            Assert.True(firstRun.RemindersSent24h >= 1);

            // Second run right away MUST send 0 duplicates
            var secondRun = await outboxUc.RunDueRemindersAsync();
            Assert.Equal(0, secondRun.TotalSent);

            var outboxList = await outboxUc.GetMessagesAsync();
            Assert.Equal(firstRun.TotalSent, outboxList.Count);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task FamilyDependents_BookingAndStrictIdorIsolation_WorkEndToEnd()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.FirstAsync();
            var pats = await db.Patients.Include(p => p.UserAccount).Take(2).ToListAsync();
            var day = new DateOnly(2026, 12, 26);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(11, 0)), DurationMinutes = 30, ClinicRoom = "P.201" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var p1Actor = new ActorContext(pats[0].UserAccount!.Id, pats[0].UserAccount!.UserName, pats[0].Name, UserRole.Patient, PatientId: pats[0].Id);
            var p2Actor = new ActorContext(pats[1].UserAccount!.Id, pats[1].UserAccount!.UserName, pats[1].Name, UserRole.Patient, PatientId: pats[1].Id);

            var familyUc = new FamilyUseCase(db, clock);
            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);

            var depRes = await familyUc.CreateDependentAsync(p1Actor, new("Bé Nguyễn An Nhiên", new DateOnly(2019, 5, 10), "Nữ", "0912345678", "Con", "Khám định kỳ"));
            Assert.True(depRes.Success);
            int depId = depRes.Value!.Id;

            var optionsList = await familyUc.GetBookablePatientsAsync(p1Actor);
            Assert.Equal(2, optionsList.Count);

            // Patient 1 books for their dependent -> Allowed!
            var bookOk = await bookingUc.CreateBookingAsync(p1Actor, new(depId, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(8, 0)), "Khám cho con"));
            Assert.True(bookOk.Success);
            Assert.Equal(depId, bookOk.Value!.PatientId);

            // Patient 1 sees dependent's visit in GetPatientVisitsAsync
            var p1Visits = await bookingUc.GetPatientVisitsAsync(p1Actor);
            Assert.Contains(p1Visits, v => v.Id == bookOk.Value.Id);

            // Patient 2 tries to book for Patient 1's dependent -> IDOR Forbidden!
            var idorBook = await bookingUc.CreateBookingAsync(p2Actor, new(depId, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(9, 30)), day.ToDateTime(new TimeOnly(9, 0)), "IDOR"));
            Assert.False(idorBook.Success);
            Assert.Equal(AppErrorCode.Forbidden, idorBook.ErrorCode);

            // Patient 2 tries to read dependent's ticket -> IDOR Forbidden!
            var idorRead = await bookingUc.GetVisitForActorAsync(p2Actor, bookOk.Value.Id);
            Assert.False(idorRead.Success);
            Assert.Equal(AppErrorCode.Forbidden, idorRead.ErrorCode);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task LoginAttemptGuard_Feedback_Heatmap_And_SystemTools_EnforceRules()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var hasher = new PasswordHasher<AppUserEntity>();
            var guard = new LoginAttemptGuard(clock);
            var authUc = new AuthUseCase(db, hasher, clock, guard);

            // 5 wrong attempts trigger lockout + LOGIN_LOCKED audit entry
            for (int i = 0; i < 4; i++)
            {
                var r = await authUc.AuthenticateAsync("patient01", "wrong-pass", "127.0.0.1");
                Assert.False(r.Success);
                Assert.Equal(AppErrorCode.Validation, r.ErrorCode);
            }
            var fifth = await authUc.AuthenticateAsync("patient01", "wrong-pass", "127.0.0.1");
            Assert.False(fifth.Success);
            Assert.Equal(AppErrorCode.Forbidden, fifth.ErrorCode);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "LOGIN_LOCKED" && a.EntityRef == "patient01"));

            // Even correct password is rejected during lockout window
            var blockedRight = await authUc.AuthenticateAsync("patient01", DatabaseSeeder.DefaultPassword, "127.0.0.1");
            Assert.False(blockedRight.Success);
            Assert.Equal(AppErrorCode.Forbidden, blockedRight.ErrorCode);

            // Advance 6 minutes -> lockout expires, valid login succeeds
            clock.Advance(TimeSpan.FromMinutes(6));
            var unlocked = await authUc.AuthenticateAsync("patient01", DatabaseSeeder.DefaultPassword, "127.0.0.1");
            Assert.True(unlocked.Success);

            // Feedback requires check-in first, then updates Dashboard analytics + PeakHeatmap
            var doc = await db.Doctors.FirstAsync();
            var pat = await db.Patients.Include(p => p.UserAccount).FirstAsync(p => p.UserAccount!.UserName == "patient01");
            var day = new DateOnly(2026, 12, 27);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(9, 0)), End = day.ToDateTime(new TimeOnly(11, 0)), DurationMinutes = 30, ClinicRoom = "P.101" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);
            var feedbackUc = new FeedbackUseCase(db, clock);
            var analyticsUc = new AnalyticsUseCase(db, clock);
            var patActor = new ActorContext(pat.UserAccount!.Id, pat.UserAccount!.UserName, pat.Name, UserRole.Patient, PatientId: pat.Id);
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            var booked = await bookingUc.CreateBookingAsync(patActor, new(pat.Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(9, 30)), day.ToDateTime(new TimeOnly(9, 0)), "Khám"));
            Assert.True(booked.Success);

            // Before check-in -> rejected
            var earlyRate = await feedbackUc.SubmitFeedbackAsync(patActor, new(booked.Value!.Id, 5, "Tốt"));
            Assert.False(earlyRate.Success);
            Assert.Equal(AppErrorCode.PolicyViolation, earlyRate.ErrorCode);

            // After check-in -> accepted
            Assert.True((await bookingUc.CheckInVisitAsync(adminActor, booked.Value.Id)).Success);
            Assert.True((await feedbackUc.SubmitFeedbackAsync(patActor, new(booked.Value.Id, 5, "Tiếp đón nhanh chóng"))).Success);

            var dash = await analyticsUc.GetDashboardAsync(day, day);
            Assert.Equal(5.0, dash.AverageRating);
            Assert.Equal(1, dash.RatedVisitsCount);
            Assert.NotNull(dash.PeakHeatmap);
            Assert.Equal(7 * 11, dash.PeakHeatmap!.Count);

            // SystemTools: SQLite backup header & BR-06 reset guard
            var seeder = new DatabaseSeeder(db, hasher, clock);
            var prodTools = new SystemToolsUseCase(db, seeder, new CareFlowDatabaseOptions { Provider = "Sqlite", SqlitePath = dbPath, SeedInitialData = false }, clock);
            var backupRes = await prodTools.CreateSqliteBackupAsync(adminActor);
            Assert.True(backupRes.Success);
            Assert.StartsWith("SQLite format 3", Encoding.ASCII.GetString(backupRes.Value.Bytes, 0, 15));

            var blockedReset = await prodTools.ResetDemoDataAsync(adminActor);
            Assert.False(blockedReset.Success);
            Assert.Equal(AppErrorCode.PolicyViolation, blockedReset.ErrorCode);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task MinimalSeed_ClearOperationalData_And_TodayPendingCheckIns_WorkCleanly()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-minimal-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)); // 08:00 UTC+7
        var keyedLock = new KeyedAsyncLock();
        var notifier = new CapturingNotifier();
        var hasher = new PasswordHasher<AppUserEntity>();

        try
        {
            await using var db = new CareFlowDbContext(options);
            var seeder = new DatabaseSeeder(db, hasher, clock);
            await seeder.EnsureCreatedAndSeedAsync(true, "Minimal");

            var today = new DateOnly(2026, 12, 10);
            var todayStart = today.ToDateTime(TimeOnly.MinValue);
            var todayEnd = today.AddDays(1).ToDateTime(TimeOnly.MinValue);

            Assert.Equal(5, await db.Specialties.CountAsync());
            Assert.Equal(10, await db.Doctors.CountAsync());
            Assert.Equal(1, await db.Patients.CountAsync());
            Assert.Equal(13, await db.AppUsers.CountAsync());
            var receptionUser = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == "reception01");
            Assert.NotNull(receptionUser);
            Assert.Equal("Receptionist", receptionUser!.RoleCode);
            Assert.True(receptionUser.IsEnabled);
            Assert.True(await db.Shifts.CountAsync(s => s.Start >= todayStart) > 0);
            Assert.Equal(0, await db.Visits.CountAsync());
            Assert.Equal(0, await db.Notifications.CountAsync());
            Assert.Equal(0, await db.AuditLogs.CountAsync());
            Assert.Equal(0, await db.OutboxMessages.CountAsync());

            var shift = await db.Shifts
                .Where(s => s.Start >= todayStart && s.Start < todayEnd)
                .OrderBy(s => s.Id)
                .FirstAsync();
            var patient = await db.Patients.FirstAsync();
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            var notifUc = new NotificationUseCase(db, notifier, clock);
            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock, notifUc);
            var queueUc = new QueueUseCase(db, keyedLock, notifier, clock);
            var outboxUc = new OutboxUseCase(db, notifUc, clock);

            var slotStart = shift.Start.AddMinutes(shift.DurationMinutes);
            var slotEnd = slotStart.AddMinutes(shift.DurationMinutes);

            var booked = await bookingUc.CreateBookingAsync(
                adminActor,
                new(patient.Id, shift.DoctorId, shift.Id, slotStart, slotEnd, slotStart, "Khám kiểm tra sức khỏe", 100, true));
            Assert.True(booked.Success);

            var pendingBefore = await queueUc.GetTodayPendingCheckInsAsync(today);
            var pendingItem = Assert.Single(pendingBefore);
            Assert.Equal(booked.Value!.BookingCode, pendingItem.BookingCode);

            var reminderRun = await outboxUc.RunDueRemindersAsync();
            Assert.True(reminderRun.TotalSent >= 1);
            Assert.True(await db.OutboxMessages.CountAsync() >= 1);
            Assert.True(await db.Notifications.CountAsync() >= 1);

            var checkIn = await queueUc.CheckInByCodeAsync(adminActor, booked.Value.BookingCode);
            Assert.True(checkIn.Success);
            Assert.Equal(1, checkIn.Value!.QueueNumber);

            var pendingAfter = await queueUc.GetTodayPendingCheckInsAsync(today);
            Assert.Empty(pendingAfter);

            var board = await queueUc.GetLiveQueueBoardAsync(today);
            Assert.Contains(board, r => r.CurrentServing is not null && r.CurrentServing.BookingCode == booked.Value.BookingCode);

            var tools = new SystemToolsUseCase(
                db,
                seeder,
                new CareFlowDatabaseOptions { Provider = "Sqlite", SqlitePath = dbPath, SeedInitialData = true, SeedMode = "Minimal" },
                clock);
            var clearRes = await tools.ClearOperationalDataAsync(adminActor);
            Assert.True(clearRes.Success);

            Assert.Equal(0, await db.Visits.CountAsync());
            Assert.Equal(0, await db.Notifications.CountAsync());
            Assert.Equal(0, await db.OutboxMessages.CountAsync());
            Assert.Equal(5, await db.Specialties.CountAsync());
            Assert.Equal(10, await db.Doctors.CountAsync());
            Assert.Equal(13, await db.AppUsers.CountAsync());
            var receptionAfterClear = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == "reception01");
            Assert.NotNull(receptionAfterClear);
            Assert.Equal("Receptionist", receptionAfterClear!.RoleCode);
        }
        finally { Cleanup(dbPath); }
    }
}
