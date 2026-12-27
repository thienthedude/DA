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

public sealed class BookingConcurrencyAndAuditTests
{
    private sealed class FixedClock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }

    private sealed class CapturingRealtimeNotifier : IRealtimeNotifier
    {
        public ConcurrentBag<ScheduleChangedEvent> Events { get; } = [];
        public ConcurrentBag<UserNotificationEvent> UserNotifications { get; } = [];
        public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default)
        {
            Events.Add(evt);
            return Task.CompletedTask;
        }
        public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default)
        {
            UserNotifications.Add(evt);
            return Task.CompletedTask;
        }
        public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task<(string DbPath, DbContextOptions<CareFlowDbContext> Options, FixedClock Clock, KeyedAsyncLock Lock, CapturingRealtimeNotifier Realtime)> CreateDbAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-test-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero)); // 07:00 UTC+7
        var keyedLock = new KeyedAsyncLock();
        var realtime = new CapturingRealtimeNotifier();

        await using var db = new CareFlowDbContext(options);
        var seeder = new DatabaseSeeder(db, new PasswordHasher<AppUserEntity>(), clock);
        await seeder.EnsureCreatedAndSeedAsync(true);
        await seeder.EnsureCreatedAndSeedAsync(true); // idempotency check
        return (dbPath, options, clock, keyedLock, realtime);
    }

    private static void Cleanup(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
    }

    [Fact]
    public async Task Seeder_CreatesCleanBalancedPi42Data_WithoutNumericSuffixes()
    {
        var (dbPath, options, _, _, _) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            Assert.Equal(5, await db.Specialties.CountAsync());
            Assert.Equal(10, await db.Doctors.CountAsync());
            Assert.Equal(50, await db.Patients.CountAsync());
            Assert.Equal(62, await db.AppUsers.CountAsync());
            var receptionUser = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == "reception01");
            Assert.NotNull(receptionUser);
            Assert.Equal("Receptionist", receptionUser!.RoleCode);
            Assert.True(receptionUser.IsEnabled);
            Assert.True(await db.Visits.CountAsync() >= 100);
            Assert.True(await db.AuditLogs.CountAsync() >= 10);

            // Clean natural Vietnamese names (no "(01)" clutter!)
            var allNames = await db.Patients.Select(p => p.Name).ToListAsync();
            Assert.All(allNames, name => Assert.DoesNotContain("(01)", name));

            // Evenly spread across all 9 days so dashboard charts have zero artificial empty future cliff
            var distinctDays = await db.Visits.Select(v => v.Start.Date).Distinct().CountAsync();
            Assert.Equal(9, distinctDays);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task BR05_ParallelConcurrentBooking_ExactlyOneWins_PublishesSignalR_AndWritesAuditLog()
    {
        var (dbPath, options, clock, keyedLock, realtime) = await CreateDbAsync();
        try
        {
            int doctorId, shiftId, p1Id, p2Id;
            var day = new DateOnly(2026, 12, 16);
            DateTime slotStart = day.ToDateTime(new TimeOnly(14, 0));
            DateTime slotEnd = day.ToDateTime(new TimeOnly(14, 30));

            await using (var db = new CareFlowDbContext(options))
            {
                doctorId = (await db.Doctors.FirstAsync()).Id;
                var shift = new ShiftEntity { DoctorId = doctorId, Start = day.ToDateTime(new TimeOnly(14, 0)), End = day.ToDateTime(new TimeOnly(16, 0)), DurationMinutes = 30, ClinicRoom = "P.999" };
                db.Shifts.Add(shift);
                await db.SaveChangesAsync();
                shiftId = shift.Id;
                var pats = await db.Patients.Take(2).ToListAsync();
                p1Id = pats[0].Id; p2Id = pats[1].Id;
            }

            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<AppResult<VisitDetailDto>> BookAsync(ActorContext actor, int patientId)
            {
                await barrier.Task;
                await using var ctx = new CareFlowDbContext(options);
                var uc = new BookingUseCase(ctx, keyedLock, realtime, clock);
                return await uc.CreateBookingAsync(actor, new(patientId, doctorId, shiftId, slotStart, slotEnd, slotStart, "Khám song song"));
            }

            var t1 = BookAsync(new(101, "p1", "Patient 1", UserRole.Patient, PatientId: p1Id), p1Id);
            var t2 = BookAsync(new(102, "p2", "Patient 2", UserRole.Patient, PatientId: p2Id), p2Id);
            barrier.SetResult();
            var results = await Task.WhenAll(t1, t2);

            Assert.Equal(1, results.Count(r => r.Success));
            var failed = results.Single(r => !r.Success);
            Assert.Equal(AppErrorCode.Conflict, failed.ErrorCode);

            // Real-time event emitted & AuditLog recorded
            Assert.Single(realtime.Events);
            Assert.Equal("BOOK_CREATED", realtime.Events.First().EventType);

            await using (var verifyDb = new CareFlowDbContext(options))
            {
                var winnerCode = results.Single(r => r.Success).Value!.BookingCode;
                Assert.True(await verifyDb.AuditLogs.AnyAsync(a => a.Action == "BOOK_CREATED" && a.EntityRef == winnerCode));
            }
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task OptimisticConcurrency_StaleConcurrencyStamp_ReturnsConcurrencyConflict()
    {
        var (dbPath, options, clock, keyedLock, realtime) = await CreateDbAsync();
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doc = await db.Doctors.FirstAsync();
            var pat = await db.Patients.FirstAsync();
            var day = new DateOnly(2026, 12, 18);
            var shift = new ShiftEntity { DoctorId = doc.Id, Start = day.ToDateTime(new TimeOnly(8, 0)), End = day.ToDateTime(new TimeOnly(11, 0)), DurationMinutes = 30, ClinicRoom = "P.101" };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var uc = new BookingUseCase(db, keyedLock, realtime, clock);
            var patActor = new ActorContext(10, "patient01", pat.Name, UserRole.Patient, PatientId: pat.Id);
            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);

            var created = await uc.CreateBookingAsync(patActor, new(pat.Id, doc.Id, shift.Id, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(9, 30)), day.ToDateTime(new TimeOnly(9, 0)), "Test"));
            Assert.True(created.Success);
            var staleStamp = created.Value!.ConcurrencyStamp;

            // Admin confirms first -> changes ConcurrencyStamp
            var confirmed = await uc.ConfirmBookingAsync(adminActor, created.Value.Id, staleStamp);
            Assert.True(confirmed.Success);

            // Patient tries to cancel using the STALE stamp -> blocked with ConcurrencyConflict!
            var staleCancel = await uc.CancelBookingAsync(patActor, created.Value.Id, "Hủy", staleStamp);
            Assert.False(staleCancel.Success);
            Assert.Equal(AppErrorCode.ConcurrencyConflict, staleCancel.ErrorCode);
        }
        finally { Cleanup(dbPath); }
    }
}
