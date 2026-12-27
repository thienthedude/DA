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

public sealed class V4ClinicalWorkflowTests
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

        public Task PublishScheduleChangedAsync(ScheduleChangedEvent evt, CancellationToken ct = default)
        {
            ScheduleEvents.Add(evt);
            return Task.CompletedTask;
        }

        public Task PublishUserNotificationAsync(UserNotificationEvent evt, CancellationToken ct = default)
        {
            UserEvents.Add(evt);
            return Task.CompletedTask;
        }

        public Task PublishQueueChangedAsync(QueueChangedEvent evt, CancellationToken ct = default)
        {
            QueueEvents.Add(evt);
            return Task.CompletedTask;
        }
    }

    private static async Task<(string DbPath, DbContextOptions<CareFlowDbContext> Options, MutableClock Clock, KeyedAsyncLock Lock, CapturingNotifier Notifier)> CreateDbAsync(
        string seedMode = "FullSample",
        DateTimeOffset? initialUtc = null)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-v4-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
        var clock = new MutableClock(initialUtc ?? new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)); // 08:00 UTC+7
        var keyedLock = new KeyedAsyncLock();
        var notifier = new CapturingNotifier();

        await using var db = new CareFlowDbContext(options);
        var seeder = new DatabaseSeeder(db, new PasswordHasher<AppUserEntity>(), clock);
        await seeder.EnsureCreatedAndSeedAsync(true, seedMode);
        return (dbPath, options, clock, keyedLock, notifier);
    }

    private static void Cleanup(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
    }

    [Fact]
    public async Task ClinicalLifecycle_CallIntoRoom_BlocksConcurrentRoomCall_Completes_UpdatesSummary_AndAllowsFeedback()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync("FullSample");
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doctor = await db.Doctors.Include(d => d.UserAccount).OrderBy(d => d.Id).FirstAsync();
            var patients = await db.Patients.Include(p => p.UserAccount).OrderBy(p => p.Id).Take(2).ToListAsync();
            var receptionUser = await db.AppUsers.FirstAsync(u => u.UserName == "reception01");

            var day = new DateOnly(2026, 12, 28);
            var shift = new ShiftEntity
            {
                DoctorId = doctor.Id,
                Start = day.ToDateTime(new TimeOnly(8, 0)),
                End = day.ToDateTime(new TimeOnly(11, 0)),
                DurationMinutes = 30,
                ClinicRoom = "P.410"
            };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var notifUc = new NotificationUseCase(db, notifier, clock);
            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock, notifUc);
            var queueUc = new QueueUseCase(db, keyedLock, notifier, clock);
            var feedbackUc = new FeedbackUseCase(db, clock);

            var doctorActor = new ActorContext(doctor.UserAccount!.Id, doctor.UserAccount.UserName, doctor.Name, UserRole.Doctor, DoctorId: doctor.Id);
            var receptionActor = new ActorContext(receptionUser.Id, receptionUser.UserName, receptionUser.FullName, UserRole.Receptionist);
            var pat1Actor = new ActorContext(patients[0].UserAccount!.Id, patients[0].UserAccount!.UserName, patients[0].Name, UserRole.Patient, PatientId: patients[0].Id);

            // 1. Book two visits for the same doctor & clinic room
            var v1 = await bookingUc.CreateBookingAsync(
                receptionActor,
                new(patients[0].Id, doctor.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 0)), day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(8, 0)), "Đau họng, ho khan", 100, true));
            var v2 = await bookingUc.CreateBookingAsync(
                receptionActor,
                new(patients[1].Id, doctor.Id, shift.Id, day.ToDateTime(new TimeOnly(8, 30)), day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(8, 30)), "Khám định kỳ", 100, true));
            Assert.True(v1.Success && v2.Success);

            // 2. Check-in both -> #01 and #02
            var checkIn1 = await queueUc.CheckInByCodeAsync(receptionActor, v1.Value!.BookingCode);
            var checkIn2 = await queueUc.CheckInByCodeAsync(receptionActor, v2.Value!.BookingCode);
            Assert.True(checkIn1.Success && checkIn2.Success);
            Assert.Equal(1, checkIn1.Value!.QueueNumber);
            Assert.Equal(2, checkIn2.Value!.QueueNumber);

            var boardBeforeCall = await queueUc.GetLiveQueueBoardAsync(day);
            var roomBeforeCall = Assert.Single(boardBeforeCall, r => r.ClinicRoom == "P.410");
            Assert.False(roomBeforeCall.IsServingActive);
            Assert.NotNull(roomBeforeCall.CurrentServing);
            Assert.False(roomBeforeCall.CurrentServing!.IsInProgress);
            Assert.Equal(1, roomBeforeCall.CurrentServing.QueueNumber);

            // Receptionist cannot call patient into clinical room
            var receptionCallDenied = await queueUc.CallPatientIntoRoomAsync(receptionActor, v1.Value.Id);
            Assert.False(receptionCallDenied.Success);
            Assert.Equal(AppErrorCode.Forbidden, receptionCallDenied.ErrorCode);

            // 3. Doctor calls #01 into room -> InProgress & live queue board reflects active serving
            clock.Advance(TimeSpan.FromMinutes(5));
            var calledIn = await queueUc.CallPatientIntoRoomAsync(doctorActor, v1.Value.Id);
            Assert.True(calledIn.Success);
            Assert.Equal(VisitStatus.InProgress, calledIn.Value!.Status);
            Assert.NotNull(calledIn.Value.StartedAtVietnam);

            var boardWhileServing = await queueUc.GetLiveQueueBoardAsync(day);
            var roomWhileServing = Assert.Single(boardWhileServing, r => r.ClinicRoom == "P.410");
            Assert.True(roomWhileServing.IsServingActive);
            Assert.NotNull(roomWhileServing.CurrentServing);
            Assert.True(roomWhileServing.CurrentServing!.IsInProgress);
            Assert.Equal(v1.Value.Id, roomWhileServing.CurrentServing.VisitId);
            Assert.Equal(1, roomWhileServing.CurrentServing.QueueNumber);
            Assert.NotNull(roomWhileServing.CurrentServing.StartedAtVietnam);
            var waitingNext = Assert.Single(roomWhileServing.WaitingList);
            Assert.Equal(v2.Value.Id, waitingNext.VisitId);
            Assert.Equal(2, waitingNext.QueueNumber);
            Assert.Contains(notifier.QueueEvents, e => e.EventType == "CALLED_IN" && e.BookingCode == v1.Value.BookingCode);
            Assert.Contains(notifier.UserEvents, e => e.UserId == pat1Actor.UserId && e.Title.Contains("Mời vào phòng khám"));

            // 4. Calling second patient into the SAME room while #01 is InProgress MUST be denied
            var concurrentCallDenied = await queueUc.CallPatientIntoRoomAsync(doctorActor, v2.Value.Id);
            Assert.False(concurrentCallDenied.Success);
            Assert.Equal(AppErrorCode.PolicyViolation, concurrentCallDenied.ErrorCode);

            // 5. Complete visit #01 with Diagnosis, DoctorAdvice, FollowUpDate
            clock.Advance(TimeSpan.FromMinutes(15));
            var followUpDate = day.AddDays(14);
            var completed = await queueUc.CompleteVisitAsync(
                doctorActor,
                new CompleteVisitCommand(v1.Value.Id, "Viêm họng cấp nhẹ", "Uống đủ nước ấm, súc miệng nước muối, nghỉ ngơi 3 ngày.", followUpDate));
            Assert.True(completed.Success);
            Assert.Equal(VisitStatus.Completed, completed.Value!.Status);
            Assert.NotNull(completed.Value.CompletedAtVietnam);
            Assert.Equal("Viêm họng cấp nhẹ", completed.Value.Diagnosis);
            Assert.Equal("Uống đủ nước ấm, súc miệng nước muối, nghỉ ngơi 3 ngày.", completed.Value.DoctorAdvice);
            Assert.Equal(followUpDate, completed.Value.FollowUpDate);

            // Patient notification for clinical summary persisted and pushed
            var summaryNotifs = await notifUc.GetForUserAsync(pat1Actor);
            Assert.Contains(summaryNotifs, n => n.LinkUrl == $"/Appointments/Summary/{v1.Value.Id}" && n.Title.Contains("kết quả khám"));
            Assert.Contains(notifier.UserEvents, e => e.UserId == pat1Actor.UserId && e.LinkUrl == $"/Appointments/Summary/{v1.Value.Id}");
            Assert.Contains(notifier.QueueEvents, e => e.EventType == "COMPLETED" && e.BookingCode == v1.Value.BookingCode);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "VISIT_COMPLETED" && a.EntityRef == v1.Value.BookingCode));

            // Completed visit is removed from live queue board; #02 advances to next-up
            var boardAfterComplete = await queueUc.GetLiveQueueBoardAsync(day);
            var roomAfterComplete = Assert.Single(boardAfterComplete, r => r.ClinicRoom == "P.410");
            Assert.False(roomAfterComplete.IsServingActive);
            Assert.NotNull(roomAfterComplete.CurrentServing);
            Assert.Equal(v2.Value.Id, roomAfterComplete.CurrentServing!.VisitId);
            Assert.Equal(2, roomAfterComplete.CurrentServing.QueueNumber);
            Assert.False(roomAfterComplete.CurrentServing.IsInProgress);
            Assert.Empty(roomAfterComplete.WaitingList);

            // 6. Update clinical summary on Completed visit
            var revisedFollowUp = day.AddDays(21);
            var updatedSummary = await queueUc.UpdateClinicalSummaryAsync(
                doctorActor,
                new CompleteVisitCommand(v1.Value.Id, "Viêm họng cấp đang hồi phục", "Tiếp tục giữ ấm cổ, tái khám ngay nếu sốt trên 38.5 độ.", revisedFollowUp));
            Assert.True(updatedSummary.Success);
            Assert.Equal("Viêm họng cấp đang hồi phục", updatedSummary.Value!.Diagnosis);
            Assert.Equal("Tiếp tục giữ ấm cổ, tái khám ngay nếu sốt trên 38.5 độ.", updatedSummary.Value.DoctorAdvice);
            Assert.Equal(revisedFollowUp, updatedSummary.Value.FollowUpDate);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "VISIT_SUMMARY_UPDATED" && a.EntityRef == v1.Value.BookingCode));

            var receptionUpdateDenied = await queueUc.UpdateClinicalSummaryAsync(
                receptionActor,
                new CompleteVisitCommand(v1.Value.Id, "Không hợp lệ", null, null));
            Assert.False(receptionUpdateDenied.Success);
            Assert.Equal(AppErrorCode.Forbidden, receptionUpdateDenied.ErrorCode);

            // 7. Patient submits feedback after Completed
            var feedbackRes = await feedbackUc.SubmitFeedbackAsync(pat1Actor, new SubmitFeedbackCommand(v1.Value.Id, 5, "Bác sĩ tư vấn kỹ, dễ hiểu."));
            Assert.True(feedbackRes.Success);

            var persistedVisit = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == v1.Value.Id);
            Assert.Equal(VisitStatus.Completed, persistedVisit.Status);
            Assert.Equal("Viêm họng cấp đang hồi phục", persistedVisit.Diagnosis);
            Assert.Equal(revisedFollowUp, persistedVisit.FollowUpDate);
            Assert.Equal(5, persistedVisit.Rating);
            Assert.Equal("Bác sĩ tư vấn kỹ, dễ hiểu.", persistedVisit.RatingComment);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task MarkNoShow_MarksStatusNoShow_RemovesFromQueueBoard_AndReleasesSlotForSlotRanker()
    {
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync("FullSample");
        try
        {
            await using var db = new CareFlowDbContext(options);
            var doctor = await db.Doctors.OrderBy(d => d.Id).FirstAsync();
            var patient = await db.Patients.Include(p => p.UserAccount).OrderBy(p => p.Id).FirstAsync();
            var receptionUser = await db.AppUsers.FirstAsync(u => u.UserName == "reception01");

            var day = new DateOnly(2026, 12, 29);
            var slotStart = day.ToDateTime(new TimeOnly(8, 0));
            var slotEnd = day.ToDateTime(new TimeOnly(8, 30));
            var shift = new ShiftEntity
            {
                DoctorId = doctor.Id,
                Start = day.ToDateTime(new TimeOnly(8, 0)),
                End = day.ToDateTime(new TimeOnly(9, 0)),
                DurationMinutes = 30,
                ClinicRoom = "P.411"
            };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var bookingUc = new BookingUseCase(db, keyedLock, notifier, clock);
            var queueUc = new QueueUseCase(db, keyedLock, notifier, clock);
            var scheduleUc = new ScheduleUseCase(db, clock);
            var feedbackUc = new FeedbackUseCase(db, clock);

            var receptionActor = new ActorContext(receptionUser.Id, receptionUser.UserName, receptionUser.FullName, UserRole.Receptionist);
            var patActor = new ActorContext(patient.UserAccount!.Id, patient.UserAccount.UserName, patient.Name, UserRole.Patient, PatientId: patient.Id);

            var booked = await bookingUc.CreateBookingAsync(
                receptionActor,
                new(patient.Id, doctor.Id, shift.Id, slotStart, slotEnd, slotStart, "Khám tổng quát", 100, true));
            Assert.True(booked.Success);

            var checkIn = await queueUc.CheckInByCodeAsync(receptionActor, booked.Value!.BookingCode);
            Assert.True(checkIn.Success);
            Assert.Equal(1, checkIn.Value!.QueueNumber);

            // Before MarkNoShow: visit is on live queue board and 08:00 slot is occupied
            var boardBefore = await queueUc.GetLiveQueueBoardAsync(day);
            var roomBefore = Assert.Single(boardBefore, r => r.ClinicRoom == "P.411");
            Assert.Equal(booked.Value.Id, roomBefore.CurrentServing?.VisitId);

            var domainVisitsBefore = await db.Visits.AsNoTracking()
                .Where(v => v.DoctorId == doctor.Id && v.Start >= day.ToDateTime(TimeOnly.MinValue) && v.Start < day.AddDays(1).ToDateTime(TimeOnly.MinValue))
                .Select(v => v.ToDomain())
                .ToListAsync();
            var rankedBefore = SlotRanker.Suggest(
                new SearchCriteria(doctor.SpecialtyId, doctor.Id, day, new TimeOnly(8, 0)),
                [doctor.ToDomain()],
                [shift.ToDomain()],
                domainVisitsBefore,
                BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
            Assert.DoesNotContain(rankedBefore, s => s.Start == slotStart);

            // Mark NoShow
            var noShowRes = await queueUc.MarkNoShowAsync(receptionActor, booked.Value.Id, "Gọi 3 lần bệnh nhân không có mặt");
            Assert.True(noShowRes.Success);

            var updated = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == booked.Value.Id);
            Assert.Equal(VisitStatus.NoShow, updated.Status);
            Assert.Equal("Gọi 3 lần bệnh nhân không có mặt", updated.CancelReason);
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "VISIT_NO_SHOW" && a.EntityRef == booked.Value.BookingCode));
            Assert.Contains(notifier.QueueEvents, e => e.EventType == "NO_SHOW" && e.BookingCode == booked.Value.BookingCode);

            // Removed from live queue board
            var boardAfter = await queueUc.GetLiveQueueBoardAsync(day);
            var roomAfter = Assert.Single(boardAfter, r => r.ClinicRoom == "P.411");
            Assert.False(roomAfter.IsServingActive);
            Assert.Null(roomAfter.CurrentServing);
            Assert.Empty(roomAfter.WaitingList);

            // Slot 08:00-08:30 is released and visible as free again in both SlotRanker & ScheduleUseCase
            var domainVisitsAfter = await db.Visits.AsNoTracking()
                .Where(v => v.DoctorId == doctor.Id && v.Start >= day.ToDateTime(TimeOnly.MinValue) && v.Start < day.AddDays(1).ToDateTime(TimeOnly.MinValue))
                .Select(v => v.ToDomain())
                .ToListAsync();
            var rankedAfter = SlotRanker.Suggest(
                new SearchCriteria(doctor.SpecialtyId, doctor.Id, day, new TimeOnly(8, 0)),
                [doctor.ToDomain()],
                [shift.ToDomain()],
                domainVisitsAfter,
                BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
            Assert.Contains(rankedAfter, s => s.Start == slotStart && s.End == slotEnd);

            var scheduleAfter = await scheduleUc.SuggestSlotsAsync(new SearchCriteria(doctor.SpecialtyId, doctor.Id, day, new TimeOnly(8, 0)));
            Assert.Contains(scheduleAfter.Slots, s => s.Start == slotStart && s.End == slotEnd);

            // Feedback on NoShow visit must be denied
            var noShowFeedback = await feedbackUc.SubmitFeedbackAsync(patActor, new SubmitFeedbackCommand(booked.Value.Id, 4, "Test"));
            Assert.False(noShowFeedback.Success);
            Assert.Equal(AppErrorCode.PolicyViolation, noShowFeedback.ErrorCode);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task WalkInFastCheckIn_WorksAtomically_ForBothExistingAndBrandNewWalkInPatients()
    {
        // 08:10 UTC+7 on 2026-12-10 -> Minimal seed creates morning shifts starting 08:00 today
        var (dbPath, options, clock, keyedLock, notifier) = await CreateDbAsync(
            seedMode: "Minimal",
            initialUtc: new DateTimeOffset(2026, 12, 10, 1, 10, 0, TimeSpan.Zero));
        try
        {
            await using var db = new CareFlowDbContext(options);
            var today = new DateOnly(2026, 12, 10);
            var receptionUser = await db.AppUsers.FirstAsync(u => u.UserName == "reception01");
            var existingPatient = await db.Patients.Include(p => p.UserAccount).FirstAsync();
            var doctor = await db.Doctors.OrderBy(d => d.Id).FirstAsync();

            var queueUc = new QueueUseCase(db, keyedLock, notifier, clock);
            var receptionActor = new ActorContext(receptionUser.Id, receptionUser.UserName, receptionUser.FullName, UserRole.Receptionist);
            var patientActor = new ActorContext(existingPatient.UserAccount!.Id, existingPatient.UserAccount.UserName, existingPatient.Name, UserRole.Patient, PatientId: existingPatient.Id);

            // Patient cannot perform desk walk-in check-in
            var deniedWalkIn = await queueUc.WalkInFastCheckInAsync(
                patientActor,
                new WalkInCheckInCommand(existingPatient.Id, null, null, null, doctor.SpecialtyId, doctor.Id, "Tự tiếp nhận"));
            Assert.False(deniedWalkIn.Success);
            Assert.Equal(AppErrorCode.Forbidden, deniedWalkIn.ErrorCode);

            // 1. Existing patient walk-in -> books nearest today slot + confirms + checks in + issues #01
            var existingRes = await queueUc.WalkInFastCheckInAsync(
                receptionActor,
                new WalkInCheckInCommand(existingPatient.Id, null, null, null, doctor.SpecialtyId, doctor.Id, "Khám trực tiếp khách quen"));
            Assert.True(existingRes.Success);
            Assert.False(existingRes.Value!.AlreadyCheckedIn);
            Assert.Equal(1, existingRes.Value.QueueNumber);
            Assert.Equal(existingPatient.Id, existingRes.Value.Visit.PatientId);
            Assert.Equal(VisitStatus.Confirmed, existingRes.Value.Visit.Status);
            Assert.NotNull(existingRes.Value.Visit.CheckedInAtVietnam);
            Assert.Equal(1, existingRes.Value.Visit.QueueNumber);
            Assert.Equal(today, DateOnly.FromDateTime(existingRes.Value.Visit.Start));
            Assert.StartsWith("CF-20261210-", existingRes.Value.Visit.BookingCode);
            Assert.Equal(1, await db.Patients.CountAsync());

            // 2. Brand-new walk-in patient -> creates Patient + books next nearest today slot + confirms + checks in + issues #02
            var newWalkInRes = await queueUc.WalkInFastCheckInAsync(
                receptionActor,
                new WalkInCheckInCommand(null, "Trần Văn Vãng Lai", "0988776655", "Nam", doctor.SpecialtyId, doctor.Id, "Ho sốt khám nhanh"));
            Assert.True(newWalkInRes.Success);
            Assert.False(newWalkInRes.Value!.AlreadyCheckedIn);
            Assert.Equal(2, newWalkInRes.Value.QueueNumber);
            Assert.Equal(VisitStatus.Confirmed, newWalkInRes.Value.Visit.Status);
            Assert.NotNull(newWalkInRes.Value.Visit.CheckedInAtVietnam);
            Assert.Equal(2, newWalkInRes.Value.Visit.QueueNumber);
            Assert.Equal(today, DateOnly.FromDateTime(newWalkInRes.Value.Visit.Start));
            Assert.NotEqual(existingRes.Value.Visit.Start, newWalkInRes.Value.Visit.Start);
            Assert.Equal(2, await db.Patients.CountAsync());

            var createdPatient = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == newWalkInRes.Value.Visit.PatientId);
            Assert.Equal("Trần Văn Vãng Lai", createdPatient.Name);
            Assert.Equal("0988776655", createdPatient.Phone);
            Assert.Equal("Nam", createdPatient.Gender);

            Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == "WALKIN_CHECKED_IN"));
            Assert.Equal(2, notifier.QueueEvents.Count(e => e.EventType == "CHECKED_IN"));

            var board = await queueUc.GetLiveQueueBoardAsync(today);
            var roomBoard = Assert.Single(board, r => r.ClinicRoom == doctor.ClinicRoom);
            Assert.NotNull(roomBoard.CurrentServing);
            Assert.Equal(1, roomBoard.CurrentServing!.QueueNumber);
            Assert.Equal(existingRes.Value.Visit.BookingCode, roomBoard.CurrentServing.BookingCode);
            var waiting = Assert.Single(roomBoard.WaitingList);
            Assert.Equal(2, waiting.QueueNumber);
            Assert.Equal(newWalkInRes.Value.Visit.BookingCode, waiting.BookingCode);
        }
        finally { Cleanup(dbPath); }
    }

    [Fact]
    public async Task LegacySqliteSchema_AutoUpgradesV4ColumnsAndReceptionist_WithoutThrowingOrLosingRows()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"careflow-legacy-{Guid.NewGuid():N}.db");
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        var hasher = new PasswordHasher<AppUserEntity>();

        try
        {
            // Manually create an older SQLite database missing the 5 v4 Visit columns and Receptionist role/user
            await using (var rawConn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await rawConn.OpenAsync();
                await using var cmd = rawConn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE "AppRole" (
                        "Code" TEXT NOT NULL CONSTRAINT "PK_AppRole" PRIMARY KEY
                    );
                    CREATE TABLE "Specialty" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Specialty" PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "Code" TEXT NOT NULL,
                        "Description" TEXT NOT NULL,
                        "IconKey" TEXT NOT NULL,
                        "ConcurrencyStamp" TEXT NOT NULL
                    );
                    CREATE TABLE "Doctor" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Doctor" PRIMARY KEY AUTOINCREMENT,
                        "SpecialtyId" INTEGER NOT NULL,
                        "Name" TEXT NOT NULL,
                        "Title" TEXT NOT NULL,
                        "YearsExperience" INTEGER NOT NULL,
                        "ClinicRoom" TEXT NOT NULL,
                        "Bio" TEXT NOT NULL,
                        "IsActive" INTEGER NOT NULL,
                        "ConcurrencyStamp" TEXT NOT NULL
                    );
                    CREATE TABLE "Patient" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Patient" PRIMARY KEY AUTOINCREMENT,
                        "Name" TEXT NOT NULL,
                        "DateOfBirth" TEXT NULL,
                        "Gender" TEXT NOT NULL,
                        "Phone" TEXT NOT NULL,
                        "Email" TEXT NOT NULL,
                        "Address" TEXT NOT NULL,
                        "Notes" TEXT NOT NULL,
                        "ConcurrencyStamp" TEXT NOT NULL
                    );
                    CREATE TABLE "AppUser" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_AppUser" PRIMARY KEY AUTOINCREMENT,
                        "UserName" TEXT NOT NULL,
                        "PasswordHash" TEXT NOT NULL,
                        "FullName" TEXT NOT NULL,
                        "Email" TEXT NOT NULL,
                        "RoleCode" TEXT NOT NULL,
                        "DoctorId" INTEGER NULL,
                        "PatientId" INTEGER NULL,
                        "AuthSubject" TEXT NULL,
                        "IsEnabled" INTEGER NOT NULL,
                        "CreatedAtUtc" TEXT NOT NULL
                    );
                    CREATE TABLE "Shift" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Shift" PRIMARY KEY AUTOINCREMENT,
                        "DoctorId" INTEGER NOT NULL,
                        "Start" TEXT NOT NULL,
                        "End" TEXT NOT NULL,
                        "DurationMinutes" INTEGER NOT NULL,
                        "ClinicRoom" TEXT NOT NULL,
                        "ConcurrencyStamp" TEXT NOT NULL
                    );
                    CREATE TABLE "Visit" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Visit" PRIMARY KEY AUTOINCREMENT,
                        "BookingCode" TEXT NOT NULL,
                        "PatientId" INTEGER NOT NULL,
                        "DoctorId" INTEGER NOT NULL,
                        "ShiftId" INTEGER NOT NULL,
                        "Start" TEXT NOT NULL,
                        "End" TEXT NOT NULL,
                        "PreferredAt" TEXT NOT NULL,
                        "Status" TEXT NOT NULL,
                        "Reason" TEXT NOT NULL,
                        "CancelReason" TEXT NULL,
                        "MatchScore" INTEGER NOT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        "UpdatedAtUtc" TEXT NOT NULL,
                        "CheckedInAtUtc" TEXT NULL,
                        "QueueNumber" INTEGER NULL,
                        "Rating" INTEGER NULL,
                        "RatingComment" TEXT NULL,
                        "ConcurrencyStamp" TEXT NOT NULL
                    );
                    CREATE TABLE "AuditLog" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLog" PRIMARY KEY AUTOINCREMENT,
                        "OccurredAtUtc" TEXT NOT NULL,
                        "ActorUserId" INTEGER NULL,
                        "ActorUserName" TEXT NOT NULL,
                        "ActorRole" TEXT NOT NULL,
                        "Action" TEXT NOT NULL,
                        "EntityType" TEXT NOT NULL,
                        "EntityRef" TEXT NOT NULL,
                        "Summary" TEXT NOT NULL
                    );
                    CREATE TABLE "SeedHistory" (
                        "SeedName" TEXT NOT NULL CONSTRAINT "PK_SeedHistory" PRIMARY KEY,
                        "AppliedUtc" TEXT NOT NULL
                    );

                    INSERT INTO "AppRole" ("Code") VALUES ('Admin'), ('Doctor'), ('Patient');
                    INSERT INTO "Specialty" ("Id", "Name", "Code", "Description", "IconKey", "ConcurrencyStamp")
                    VALUES (1, 'Nội tổng quát', 'NTQ', 'Chuyên khoa hiện hữu', 'stethoscope', 'legacy-spec-stamp');
                    INSERT INTO "Doctor" ("Id", "SpecialtyId", "Name", "Title", "YearsExperience", "ClinicRoom", "Bio", "IsActive", "ConcurrencyStamp")
                    VALUES (1, 1, 'BS. Nguyễn Minh An', 'BS CKI', 10, 'P.101', 'Hồ sơ cũ', 1, 'legacy-doc-stamp');
                    INSERT INTO "Patient" ("Id", "Name", "DateOfBirth", "Gender", "Phone", "Email", "Address", "Notes", "ConcurrencyStamp")
                    VALUES (1, 'Nguyễn Văn Cũ', '1992-04-15', 'Nam', '0912345678', 'old@careflow.vn', 'Hà Nội', 'Hồ sơ hiện hữu', 'legacy-pat-stamp');
                    INSERT INTO "AppUser" ("Id", "UserName", "PasswordHash", "FullName", "Email", "RoleCode", "DoctorId", "PatientId", "AuthSubject", "IsEnabled", "CreatedAtUtc")
                    VALUES
                        (1, 'admin', 'placeholder-hash', 'Quản trị cũ', 'admin@careflow.vn', 'Admin', NULL, NULL, 'local:admin', 1, '2026-12-01 00:00:00'),
                        (2, 'patient01', 'placeholder-hash', 'Nguyễn Văn Cũ', 'old@careflow.vn', 'Patient', NULL, 1, 'local:patient01', 1, '2026-12-01 00:00:00');
                    INSERT INTO "Shift" ("Id", "DoctorId", "Start", "End", "DurationMinutes", "ClinicRoom", "ConcurrencyStamp")
                    VALUES (1, 1, '2026-12-10 08:00:00', '2026-12-10 12:00:00', 30, 'P.101', 'legacy-shift-stamp');
                    INSERT INTO "Visit" ("Id", "BookingCode", "PatientId", "DoctorId", "ShiftId", "Start", "End", "PreferredAt", "Status", "Reason", "CancelReason", "MatchScore", "CreatedAtUtc", "UpdatedAtUtc", "CheckedInAtUtc", "QueueNumber", "Rating", "RatingComment", "ConcurrencyStamp")
                    VALUES (1, 'CF-20261210-7777', 1, 1, 1, '2026-12-10 08:30:00', '2026-12-10 09:00:00', '2026-12-10 08:30:00', 'Confirmed', 'Khám lịch sử cũ', NULL, 98, '2026-12-09 01:00:00', '2026-12-09 01:15:00', NULL, NULL, NULL, NULL, 'legacy-visit-stamp');
                    INSERT INTO "SeedHistory" ("SeedName", "AppliedUtc")
                    VALUES ('CareFlow-Minimal-v3', '2026-12-01 00:00:00');
                    """;
                await cmd.ExecuteNonQueryAsync();

                // Sanity check before auto-upgrade
                var beforeCols = await GetTableColumnsAsync(rawConn, "Visit");
                foreach (var col in new[] { "StartedAtUtc", "CompletedAtUtc", "Diagnosis", "DoctorAdvice", "FollowUpDate" })
                {
                    Assert.DoesNotContain(col, beforeCols, StringComparer.OrdinalIgnoreCase);
                }
            }

            // Run auto-upgrade via DatabaseSeeder twice (upgrade + idempotency)
            var options = new DbContextOptionsBuilder<CareFlowDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            await using (var db = new CareFlowDbContext(options))
            {
                var seeder = new DatabaseSeeder(db, hasher, clock);
                await seeder.EnsureCreatedAndSeedAsync(true, "Minimal");
                await seeder.EnsureCreatedAndSeedAsync(true, "Minimal");
            }

            // Verify upgraded schema columns via PRAGMA table_info
            await using (var verifyConn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await verifyConn.OpenAsync();
                var visitCols = await GetTableColumnsAsync(verifyConn, "Visit");
                foreach (var col in new[] { "StartedAtUtc", "CompletedAtUtc", "Diagnosis", "DoctorAdvice", "FollowUpDate" })
                {
                    Assert.Contains(col, visitCols, StringComparer.OrdinalIgnoreCase);
                }

                var patientCols = await GetTableColumnsAsync(verifyConn, "Patient");
                Assert.Contains("GuardianUserId", patientCols, StringComparer.OrdinalIgnoreCase);
                Assert.Contains("Relationship", patientCols, StringComparer.OrdinalIgnoreCase);
            }

            // Verify Receptionist role + reception01 user created AND all pre-existing rows intact via EF Core
            await using (var verifyDb = new CareFlowDbContext(options))
            {
                Assert.True(await verifyDb.AppRoles.AnyAsync(r => r.Code == "Receptionist"));

                var receptionUser = await verifyDb.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == "reception01");
                Assert.NotNull(receptionUser);
                Assert.Equal("Receptionist", receptionUser!.RoleCode);
                Assert.True(receptionUser.IsEnabled);

                // Existing rows preserved without data loss
                Assert.Equal(3, await verifyDb.AppUsers.CountAsync());
                Assert.True(await verifyDb.AppUsers.AnyAsync(u => u.UserName == "admin"));
                Assert.True(await verifyDb.AppUsers.AnyAsync(u => u.UserName == "patient01"));

                var preservedSpec = await verifyDb.Specialties.AsNoTracking().SingleAsync();
                Assert.Equal("Nội tổng quát", preservedSpec.Name);

                var preservedPat = await verifyDb.Patients.AsNoTracking().SingleAsync();
                Assert.Equal("Nguyễn Văn Cũ", preservedPat.Name);

                var preservedVisit = await verifyDb.Visits.AsNoTracking().SingleAsync();
                Assert.Equal("CF-20261210-7777", preservedVisit.BookingCode);
                Assert.Equal(VisitStatus.Confirmed, preservedVisit.Status);
                Assert.Equal("Khám lịch sử cũ", preservedVisit.Reason);
                Assert.Null(preservedVisit.StartedAtUtc);
                Assert.Null(preservedVisit.CompletedAtUtc);
                Assert.Null(preservedVisit.Diagnosis);
                Assert.Null(preservedVisit.DoctorAdvice);
                Assert.Null(preservedVisit.FollowUpDate);
            }
        }
        finally { Cleanup(dbPath); }
    }

    private static async Task<List<string>> GetTableColumnsAsync(SqliteConnection conn, string tableName)
    {
        var cols = new List<string>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info('{tableName}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            cols.Add(reader.GetString(1));
        }
        return cols;
    }
}
