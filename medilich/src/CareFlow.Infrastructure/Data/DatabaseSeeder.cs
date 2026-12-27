using System.Globalization;
using CareFlow.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.Data;

public sealed class DatabaseSeeder(
    CareFlowDbContext db,
    IPasswordHasher<AppUserEntity> passwordHasher,
    TimeProvider clock)
{
    public const string CurrentSeedName = "CareFlow-PI42-v2";
    public const string MinimalSeedName = "CareFlow-Minimal-v3";
    public const string DefaultPassword = "CareFlow@123";

    private static readonly string[] PatientFullNames =
    [
        "Nguyễn Minh Anh", "Trần Thu Hương", "Lê Quốc Khang", "Phạm Ngọc Linh", "Hoàng Hải Nam",
        "Vũ Phương Trang", "Phan Đức Quân", "Đặng Thảo Vy", "Bùi Tiến Dũng", "Đỗ Xuân Mai",
        "Nguyễn Gia Huy", "Trần Bảo Ngọc", "Lê Hoàng Phúc", "Phạm Quỳnh Anh", "Hoàng Tuấn Kiệt",
        "Vũ Thanh Hà", "Phan Trọng Nghĩa", "Đặng Khánh Linh", "Bùi Quang Minh", "Đỗ Mỹ Duyên",
        "Nguyễn Nhật Tân", "Trần Kim Ngân", "Lê Anh Khoa", "Phạm Thảo Nguyên", "Hoàng Đức Thịnh",
        "Vũ Thùy Dương", "Phan Văn Hùng", "Đặng Bảo Châu", "Bùi Hữu Lộc", "Đỗ Minh Thư",
        "Nguyễn Thành Đạt", "Trần Lan Anh", "Lê Gia Bảo", "Phạm Hải Yến", "Hoàng Minh Khôi",
        "Vũ Diệu Linh", "Phan Duy Khánh", "Đặng Ngọc Hân", "Bùi Trung Kiên", "Đỗ Thanh Tâm",
        "Nguyễn Việt Anh", "Trần Hồng Nhung", "Lê Đăng Khôi", "Phạm Mai Phương", "Hoàng Thế Vinh",
        "Vũ Anh Thư", "Phan Quốc Bảo", "Đặng Thu Thảo", "Bùi Minh Đức", "Đỗ Khánh An"
    ];

    public async Task EnsureCreatedAndSeedAsync(bool seedInitialData, string seedMode = "FullSample", CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);
        await EnsureSchemaUpgradeAsync(ct);
        await EnsureRolesAsync(ct);

        if (!seedInitialData) return;
        var isMinimal = string.Equals(seedMode, "Minimal", StringComparison.OrdinalIgnoreCase);

        if (await db.SeedHistory.AnyAsync(x => x.SeedName == CurrentSeedName || x.SeedName == MinimalSeedName, ct)
            || await db.Specialties.AnyAsync(ct)
            || await db.AppUsers.AnyAsync(ct))
        {
            await EnsureReceptionistUserAsync(ct);
            if (!isMinimal)
            {
                await EnsureV2SampleNotificationsAsync(ct);
            }
            await EnsureRollingUpcomingShiftsAsync(ct);
            return;
        }

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var nowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(nowVietnam);
        var inv = CultureInfo.InvariantCulture;

        // 1. 5 Specialties
        var specialties = new List<SpecialtyEntity>
        {
            new() { Name = "Nội tổng quát", Code = "NTQ", IconKey = "stethoscope", Description = "Khám sức khỏe định kỳ, theo dõi huyết áp, tim mạch cơ bản và tư vấn chăm sóc toàn diện." },
            new() { Name = "Nhi khoa", Code = "NHI", IconKey = "baby", Description = "Khám ngoại trú, theo dõi thể chất, tăng trưởng và lịch chăm sóc cho trẻ nhỏ." },
            new() { Name = "Da liễu", Code = "DAL", IconKey = "sparkles", Description = "Thăm khám và chăm sóc da, tóc, móng ngoại trú an toàn cho mọi lứa tuổi." },
            new() { Name = "Nhãn khoa (Mắt)", Code = "MAT", IconKey = "eye", Description = "Đo khúc xạ, kiểm tra thị lực định kỳ và chăm sóc mắt học đường, văn phòng." },
            new() { Name = "Tai Mũi Họng", Code = "TMH", IconKey = "ear", Description = "Nội soi tai mũi họng ngoại trú, theo dõi mũi xoang và kiểm tra thính lực." }
        };
        db.Specialties.AddRange(specialties);
        await db.SaveChangesAsync(ct);

        // 2. 10 Doctors (2 per specialty)
        var doctorSeeds = new (int SpecIdx, string Name, string Title, int Years, string Room, string Bio)[]
        {
            (0, "BS. Nguyễn Minh An", "PGS.TS. BS Nội khoa", 16, "P.101", "Chuyên khám tổng quát và quản lý lịch theo dõi sức khỏe định kỳ."),
            (0, "BS. Trần Hoài Thanh", "ThS. BS Nội tổng quát", 11, "P.102", "Tư vấn khám định kỳ và xây dựng lịch theo dõi sức khỏe dài hạn."),
            (1, "BS. Phạm Ngọc Linh", "BS CKII Nhi khoa", 14, "P.201", "Hơn 14 năm kinh nghiệm khám ngoại trú và đồng hành cùng gia đình có trẻ nhỏ."),
            (1, "BS. Vũ Hoàng Yến", "ThS. BS Nhi khoa", 9, "P.202", "Chuyên theo dõi tăng trưởng, dinh dưỡng và lịch khám định kỳ cho trẻ."),
            (2, "BS. Đỗ Thu Hà", "BS CKI Da liễu", 10, "P.301", "Thăm khám da liễu ngoại trú và hướng dẫn chăm sóc làn da nhạy cảm."),
            (2, "BS. Bùi Quang Huy", "ThS. BS Da liễu", 8, "P.302", "Khám ngoại trú các vấn đề da liễu phổ biến và theo dõi định kỳ."),
            (3, "BS. Hoàng Gia Bảo", "BS CKII Nhãn khoa", 15, "P.401", "Đo khúc xạ và kiểm tra thị lực định kỳ cho học sinh và người trưởng thành."),
            (3, "BS. Ngô Thanh Trúc", "ThS. BS Nhãn khoa", 7, "P.402", "Tư vấn chăm sóc mắt văn phòng và lịch kiểm tra thị lực định kỳ."),
            (4, "BS. Lê Việt Khang", "BS CKII Tai Mũi Họng", 13, "P.501", "Khám nội soi tai mũi họng nhẹ nhàng, tận tình giải thích cho người bệnh."),
            (4, "BS. Đặng Hải Nam", "BS CKI Tai Mũi Họng", 9, "P.502", "Khám ngoại trú mũi xoang, họng và theo dõi thính lực định kỳ.")
        };

        var doctors = doctorSeeds.Select(d => new DoctorEntity
        {
            SpecialtyId = specialties[d.SpecIdx].Id,
            Name = d.Name,
            Title = d.Title,
            YearsExperience = d.Years,
            ClinicRoom = d.Room,
            Bio = d.Bio,
            IsActive = true
        }).ToList();
        db.Doctors.AddRange(doctors);
        await db.SaveChangesAsync(ct);

        // 3. Starter patient (Minimal) or 50 Patients (FullSample)
        string[] addresses =
        [
            "Quận Cầu Giấy, Hà Nội", "Quận Đống Đa, Hà Nội", "TP. Thái Nguyên",
            "Quận Hai Bà Trưng, Hà Nội", "Quận Thanh Xuân, Hà Nội", "Quận Ba Đình, Hà Nội"
        ];
        var patientCount = isMinimal ? 1 : 50;
        var patients = new List<PatientEntity>(patientCount);
        for (int i = 0; i < patientCount; i++)
        {
            var num = (i + 1).ToString("00", inv);
            patients.Add(new PatientEntity
            {
                Name = PatientFullNames[i],
                DateOfBirth = new DateOnly(1978 + (i % 28), 1 + (i % 12), 1 + (i % 27)),
                Gender = i % 2 == 1 ? "Nữ" : "Nam",
                Phone = $"09123000{num}",
                Email = $"patient{num}@careflow.vn",
                Address = addresses[i % addresses.Length],
                Notes = "Hồ sơ bệnh nhân ngoại trú"
            });
        }
        db.Patients.AddRange(patients);
        await db.SaveChangesAsync(ct);

        // 4. Starter Accounts (13 in Minimal; 62 in FullSample)
        var users = new List<AppUserEntity>(2 + doctors.Count + patients.Count);
        var adminUser = new AppUserEntity
        {
            UserName = "admin",
            FullName = "Quản trị viên CareFlow",
            Email = "admin@careflow.vn",
            RoleCode = "Admin",
            AuthSubject = "local:admin",
            IsEnabled = true,
            CreatedAtUtc = nowUtc.AddDays(-7)
        };
        adminUser.PasswordHash = passwordHasher.HashPassword(adminUser, DefaultPassword);
        users.Add(adminUser);

        var receptionUser = new AppUserEntity
        {
            UserName = "reception01",
            FullName = "Lễ tân Minh Thư",
            Email = "reception01@careflow.vn",
            RoleCode = "Receptionist",
            AuthSubject = "local:reception01",
            IsEnabled = true,
            CreatedAtUtc = nowUtc.AddDays(-7)
        };
        receptionUser.PasswordHash = passwordHasher.HashPassword(receptionUser, DefaultPassword);
        users.Add(receptionUser);

        for (int i = 0; i < doctors.Count; i++)
        {
            var suffix = (i + 1).ToString("00", inv);
            var u = new AppUserEntity
            {
                UserName = $"doctor{suffix}",
                FullName = doctors[i].Name,
                Email = $"doctor{suffix}@careflow.vn",
                RoleCode = "Doctor",
                DoctorId = doctors[i].Id,
                AuthSubject = $"local:doctor{suffix}",
                IsEnabled = true,
                CreatedAtUtc = nowUtc.AddDays(-7)
            };
            u.PasswordHash = passwordHasher.HashPassword(u, DefaultPassword);
            users.Add(u);
        }

        for (int i = 0; i < patients.Count; i++)
        {
            var suffix = (i + 1).ToString("00", inv);
            var u = new AppUserEntity
            {
                UserName = $"patient{suffix}",
                FullName = patients[i].Name,
                Email = patients[i].Email,
                RoleCode = "Patient",
                PatientId = patients[i].Id,
                AuthSubject = $"local:patient{suffix}",
                IsEnabled = true,
                CreatedAtUtc = nowUtc.AddDays(-6)
            };
            u.PasswordHash = passwordHasher.HashPassword(u, DefaultPassword);
            users.Add(u);
        }
        db.AppUsers.AddRange(users);
        await db.SaveChangesAsync(ct);

        // 5. Shifts: [today .. today + 6] in Minimal, [today - 2 .. today + 6] in FullSample
        var shifts = new List<ShiftEntity>();
        var startDayOffset = isMinimal ? 0 : -2;
        for (int dayOffset = startDayOffset; dayOffset <= 6; dayOffset++)
        {
            var day = today.AddDays(dayOffset);
            for (int dIdx = 0; dIdx < doctors.Count; dIdx++)
            {
                var doc = doctors[dIdx];
                int duration = (dIdx % 2 == 0) ? 30 : 20;

                shifts.Add(new ShiftEntity
                {
                    DoctorId = doc.Id,
                    Start = day.ToDateTime(new TimeOnly(8, 0)),
                    End = day.ToDateTime(new TimeOnly(12, 0)),
                    DurationMinutes = duration,
                    ClinicRoom = doc.ClinicRoom
                });

                if ((dIdx + dayOffset + 10) % 2 == 0)
                {
                    shifts.Add(new ShiftEntity
                    {
                        DoctorId = doc.Id,
                        Start = day.ToDateTime(new TimeOnly(13, 30)),
                        End = day.ToDateTime(new TimeOnly(16, 30)),
                        DurationMinutes = duration,
                        ClinicRoom = doc.ClinicRoom
                    });
                }
            }
        }
        db.Shifts.AddRange(shifts);
        await db.SaveChangesAsync(ct);

        if (isMinimal)
        {
            db.SeedHistory.Add(new SeedHistoryEntity { SeedName = MinimalSeedName, AppliedUtc = nowUtc });
            await db.SaveChangesAsync(ct);
            return;
        }

        // 6. 126 Visits evenly spread across ALL 9 days (14 visits/day -> balanced live charts with zero empty future cliff!)
        string[] reasons =
        [
            "Khám sức khỏe định kỳ theo kế hoạch",
            "Tái khám theo lịch hẹn trước",
            "Kiểm tra tổng quát ngoại trú",
            "Tư vấn chăm sóc sức khỏe định kỳ",
            "Đăng ký kiểm tra chuyên khoa theo nhu cầu"
        ];
        string[] cancelReasons =
        [
            "Bệnh nhân bận công tác đột xuất",
            "Đổi sang khung giờ khác thuận tiện hơn",
            "Thay đổi kế hoạch cá nhân"
        ];

        var visits = new List<VisitEntity>(126);
        var patientOccupied = new HashSet<(int PatientId, DateTime Start, DateTime End)>();
        int seq = 1;

        for (int dayOffset = -2; dayOffset <= 6; dayOffset++)
        {
            var day = today.AddDays(dayOffset);
            var dayMorningShifts = shifts.Where(s => DateOnly.FromDateTime(s.Start) == day && s.Start.Hour == 8).ToList();

            // Place 14 visits across the 10 doctors on each day (first 4 doctors get 2 visits, remaining 6 get 1 visit)
            for (int dIdx = 0; dIdx < dayMorningShifts.Count; dIdx++)
            {
                var shift = dayMorningShifts[dIdx];
                int[] positions = dIdx < 4 ? [0, 3] : [1];

                foreach (var pos in positions)
                {
                    var slotStart = shift.Start.AddMinutes(pos * shift.DurationMinutes);
                    var slotEnd = slotStart.AddMinutes(shift.DurationMinutes);
                    if (slotEnd > shift.End) continue;

                    int startIdx = (seq * 7 + dIdx * 3) % patients.Count;
                    PatientEntity? chosenPatient = null;
                    for (int a = 0; a < patients.Count; a++)
                    {
                        var cand = patients[(startIdx + a) % patients.Count];
                        if (!patientOccupied.Any(x => x.PatientId == cand.Id && BookingPolicy.HasOverlap(x.Start, x.End, slotStart, slotEnd)))
                        {
                            chosenPatient = cand;
                            break;
                        }
                    }
                    if (chosenPatient is null) continue;

                    var status = dayOffset < 0
                        ? (seq % 4 == 0 ? VisitStatus.Cancelled : VisitStatus.Confirmed)
                        : (seq % 3) switch
                        {
                            1 => VisitStatus.Pending,
                            2 => VisitStatus.Confirmed,
                            _ => VisitStatus.Cancelled
                        };

                    if (status is VisitStatus.Pending or VisitStatus.Confirmed)
                    {
                        patientOccupied.Add((chosenPatient.Id, slotStart, slotEnd));
                    }

                    var prefOffset = (seq % 3) switch { 0 => -15, 1 => 0, _ => 20 };
                    var preferredAt = slotStart.AddMinutes(prefOffset);
                    var createdUtc = nowUtc.AddHours(-(2 + (seq % 72)));
                    var updatedUtc = createdUtc.AddMinutes(10 + (seq % 50));

                    visits.Add(new VisitEntity
                    {
                        BookingCode = $"CF-{slotStart.ToString("yyyyMMdd", inv)}-{seq:0000}",
                        PatientId = chosenPatient.Id,
                        DoctorId = shift.DoctorId,
                        ShiftId = shift.Id,
                        Start = slotStart,
                        End = slotEnd,
                        PreferredAt = preferredAt,
                        Status = status,
                        Reason = reasons[seq % reasons.Length],
                        CancelReason = status == VisitStatus.Cancelled ? cancelReasons[seq % cancelReasons.Length] : null,
                        MatchScore = prefOffset == 0 ? 99 : prefOffset == -15 ? 93 : 89,
                        CreatedAtUtc = createdUtc,
                        UpdatedAtUtc = updatedUtc
                    });
                    seq++;
                }
            }
        }

        db.Visits.AddRange(visits);

        // 7. Seed initial AuditLog entries matching recent visits
        var recentVisits = visits.OrderByDescending(v => v.UpdatedAtUtc).Take(12).ToList();
        var docLookup = doctors.ToDictionary(d => d.Id, d => d.Name);
        var patLookup = patients.ToDictionary(p => p.Id, p => p.Name);

        foreach (var v in recentVisits)
        {
            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = v.UpdatedAtUtc,
                ActorUserName = v.Status == VisitStatus.Confirmed ? "doctor01" : "patient01",
                ActorRole = v.Status == VisitStatus.Confirmed ? "Doctor" : "Patient",
                Action = v.Status switch
                {
                    VisitStatus.Confirmed => "BOOK_CONFIRMED",
                    VisitStatus.Cancelled => "BOOK_CANCELLED",
                    _ => "BOOK_CREATED"
                },
                EntityType = "Visit",
                EntityRef = v.BookingCode,
                Summary = $"{patLookup[v.PatientId]} · {docLookup[v.DoctorId]} ({v.Start:HH:mm dd/MM/yyyy})"
            });
        }

        db.SeedHistory.Add(new SeedHistoryEntity { SeedName = CurrentSeedName, AppliedUtc = nowUtc });
        await db.SaveChangesAsync(ct);
        await EnsureV2SampleNotificationsAsync(ct);
    }

    public async Task ResetAndReseedAsync(string seedMode = "FullSample", CancellationToken ct = default)
    {
        await db.OutboxMessages.ExecuteDeleteAsync(ct);
        await db.Notifications.ExecuteDeleteAsync(ct);
        await db.WaitlistEntries.ExecuteDeleteAsync(ct);
        await db.DoctorBlockouts.ExecuteDeleteAsync(ct);
        await db.AuditLogs.ExecuteDeleteAsync(ct);
        await db.Visits.ExecuteDeleteAsync(ct);
        await db.Shifts.ExecuteDeleteAsync(ct);
        await db.AppUsers.ExecuteDeleteAsync(ct);
        await db.Patients.ExecuteDeleteAsync(ct);
        await db.Doctors.ExecuteDeleteAsync(ct);
        await db.Specialties.ExecuteDeleteAsync(ct);
        await db.SeedHistory.ExecuteDeleteAsync(ct);
        db.ChangeTracker.Clear();
        await EnsureCreatedAndSeedAsync(seedInitialData: true, seedMode: seedMode, ct: ct);
    }

    private async Task EnsureSchemaUpgradeAsync(CancellationToken ct)
    {
        if (db.Database.IsSqlite())
        {
            var conn = db.Database.GetDbConnection();
            bool shouldClose = conn.State != System.Data.ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync(ct);
            try
            {
                async Task EnsureColumnAsync(string table, string column, string sqlType)
                {
                    bool exists = false;
                    await using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = $"PRAGMA table_info('{table}');";
                        await using var reader = await cmd.ExecuteReaderAsync(ct);
                        while (await reader.ReadAsync(ct))
                        {
                            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                            {
                                exists = true;
                                break;
                            }
                        }
                    }

                    if (exists) return;

                    await using var alterCmd = conn.CreateCommand();
                    alterCmd.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {sqlType};";
                    await alterCmd.ExecuteNonQueryAsync(ct);
                }

                await EnsureColumnAsync("Visit", "CheckedInAtUtc", "TEXT NULL");
                await EnsureColumnAsync("Visit", "QueueNumber", "INTEGER NULL");
                await EnsureColumnAsync("Visit", "Rating", "INTEGER NULL");
                await EnsureColumnAsync("Visit", "RatingComment", "TEXT NULL");
                await EnsureColumnAsync("Visit", "StartedAtUtc", "TEXT NULL");
                await EnsureColumnAsync("Visit", "CompletedAtUtc", "TEXT NULL");
                await EnsureColumnAsync("Visit", "Diagnosis", "TEXT NULL");
                await EnsureColumnAsync("Visit", "DoctorAdvice", "TEXT NULL");
                await EnsureColumnAsync("Visit", "FollowUpDate", "TEXT NULL");
                await EnsureColumnAsync("Patient", "GuardianUserId", "INTEGER NULL");
                await EnsureColumnAsync("Patient", "Relationship", "TEXT NOT NULL DEFAULT ''");

                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "Notification" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_Notification" PRIMARY KEY AUTOINCREMENT,
                        "UserId" INTEGER NOT NULL,
                        "Title" TEXT NOT NULL,
                        "Body" TEXT NOT NULL,
                        "LinkUrl" TEXT NULL,
                        "Category" TEXT NOT NULL,
                        "IsRead" INTEGER NOT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_Notification_AppUser_UserId" FOREIGN KEY ("UserId") REFERENCES "AppUser" ("Id") ON DELETE CASCADE
                    );
                    CREATE INDEX IF NOT EXISTS "IX_Notification_UserId_IsRead_CreatedAtUtc" ON "Notification" ("UserId", "IsRead", "CreatedAtUtc");

                    CREATE TABLE IF NOT EXISTS "WaitlistEntry" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_WaitlistEntry" PRIMARY KEY AUTOINCREMENT,
                        "PatientId" INTEGER NOT NULL,
                        "SpecialtyId" INTEGER NOT NULL,
                        "DoctorId" INTEGER NULL,
                        "TargetDay" TEXT NOT NULL,
                        "PreferredSession" TEXT NOT NULL,
                        "Status" TEXT NOT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        "NotifiedAtUtc" TEXT NULL,
                        CONSTRAINT "FK_WaitlistEntry_Patient_PatientId" FOREIGN KEY ("PatientId") REFERENCES "Patient" ("Id") ON DELETE CASCADE,
                        CONSTRAINT "FK_WaitlistEntry_Specialty_SpecialtyId" FOREIGN KEY ("SpecialtyId") REFERENCES "Specialty" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_WaitlistEntry_Doctor_DoctorId" FOREIGN KEY ("DoctorId") REFERENCES "Doctor" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_WaitlistEntry_SpecialtyId_TargetDay_Status" ON "WaitlistEntry" ("SpecialtyId", "TargetDay", "Status");
                    CREATE INDEX IF NOT EXISTS "IX_WaitlistEntry_PatientId_TargetDay" ON "WaitlistEntry" ("PatientId", "TargetDay");

                    CREATE TABLE IF NOT EXISTS "DoctorBlockout" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_DoctorBlockout" PRIMARY KEY AUTOINCREMENT,
                        "DoctorId" INTEGER NOT NULL,
                        "Start" TEXT NOT NULL,
                        "End" TEXT NOT NULL,
                        "Reason" TEXT NOT NULL,
                        "CreatedByUserId" INTEGER NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_DoctorBlockout_Doctor_DoctorId" FOREIGN KEY ("DoctorId") REFERENCES "Doctor" ("Id") ON DELETE CASCADE
                    );
                    CREATE INDEX IF NOT EXISTS "IX_DoctorBlockout_DoctorId_Start" ON "DoctorBlockout" ("DoctorId", "Start");

                    CREATE TABLE IF NOT EXISTS "OutboxMessage" (
                        "Id" INTEGER NOT NULL CONSTRAINT "PK_OutboxMessage" PRIMARY KEY AUTOINCREMENT,
                        "VisitId" INTEGER NULL,
                        "RecipientUserId" INTEGER NULL,
                        "Channel" TEXT NOT NULL,
                        "RecipientAddress" TEXT NOT NULL,
                        "Subject" TEXT NOT NULL,
                        "Body" TEXT NOT NULL,
                        "ReminderType" TEXT NOT NULL,
                        "Status" TEXT NOT NULL,
                        "CreatedAtUtc" TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_OutboxMessage_CreatedAtUtc" ON "OutboxMessage" ("CreatedAtUtc");
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_OutboxMessage_VisitId_ReminderType" ON "OutboxMessage" ("VisitId", "ReminderType");
                    CREATE INDEX IF NOT EXISTS "IX_Patient_GuardianUserId" ON "Patient" ("GuardianUserId");
                    """, ct);
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
    }

    private async Task EnsureV2SampleNotificationsAsync(CancellationToken ct)
    {
        if (await db.Notifications.AnyAsync(ct)) return;
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var targets = await db.AppUsers.AsNoTracking()
            .Where(u => u.UserName == "admin" || u.UserName == "doctor01" || u.UserName == "patient01")
            .ToListAsync(ct);

        foreach (var u in targets)
        {
            var (title, body, link, cat) = u.RoleCode switch
            {
                "Admin" => ("Chào mừng đến với CareFlow", "Thông báo trực tuyến, quản lý hồ sơ bệnh nhân và tìm kiếm nhanh Ctrl+K đã sẵn sàng.", "/Admin/Dashboard", "info"),
                "Doctor" => ("Lịch làm việc đã đồng bộ", "Bạn có thể xem lịch khám theo Timeline từng ngày, xác nhận nhanh hàng loạt và khai báo lịch nghỉ.", "/Doctor/Schedule", "info"),
                _ => ("Trải nghiệm đặt lịch mới", "Chọn nhanh chuyên khoa, in Phiếu hẹn có mã QR offline và tải lịch .ics ngay tại Lịch hẹn của tôi.", "/Appointments", "success")
            };
            db.Notifications.Add(new NotificationEntity
            {
                UserId = u.Id,
                Title = title,
                Body = body,
                LinkUrl = link,
                Category = cat,
                IsRead = false,
                CreatedAtUtc = nowUtc
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task EnsureRollingUpcomingShiftsAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var tomorrowStart = today.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (await db.Shifts.AnyAsync(s => s.Start >= tomorrowStart, ct)) return;

        var activeDoctors = await db.Doctors.AsNoTracking()
            .Where(d => d.IsActive)
            .OrderBy(d => d.Id)
            .ToListAsync(ct);
        if (activeDoctors.Count == 0) return;

        var windowStart = today.ToDateTime(TimeOnly.MinValue);
        var windowEnd = today.AddDays(7).ToDateTime(TimeOnly.MinValue);
        var existingPairs = (await db.Shifts.AsNoTracking()
            .Where(s => s.Start >= windowStart && s.Start < windowEnd)
            .Select(s => new { s.DoctorId, Day = s.Start.Date })
            .ToListAsync(ct))
            .Select(x => (x.DoctorId, x.Day))
            .ToHashSet();

        var newShifts = new List<ShiftEntity>();
        for (int dayOffset = 0; dayOffset <= 6; dayOffset++)
        {
            var day = today.AddDays(dayOffset);
            var dayDate = day.ToDateTime(TimeOnly.MinValue);
            for (int dIdx = 0; dIdx < activeDoctors.Count; dIdx++)
            {
                var doc = activeDoctors[dIdx];
                if (existingPairs.Contains((doc.Id, dayDate))) continue;

                int duration = (dIdx % 2 == 0) ? 30 : 20;
                newShifts.Add(new ShiftEntity
                {
                    DoctorId = doc.Id,
                    Start = day.ToDateTime(new TimeOnly(8, 0)),
                    End = day.ToDateTime(new TimeOnly(12, 0)),
                    DurationMinutes = duration,
                    ClinicRoom = doc.ClinicRoom
                });

                if ((dIdx + dayOffset + 10) % 2 == 0)
                {
                    newShifts.Add(new ShiftEntity
                    {
                        DoctorId = doc.Id,
                        Start = day.ToDateTime(new TimeOnly(13, 30)),
                        End = day.ToDateTime(new TimeOnly(16, 30)),
                        DurationMinutes = duration,
                        ClinicRoom = doc.ClinicRoom
                    });
                }
            }
        }

        if (newShifts.Count > 0)
        {
            db.Shifts.AddRange(newShifts);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task EnsureRolesAsync(CancellationToken ct)
    {
        string[] required = ["Admin", "Doctor", "Patient", "Receptionist"];
        var existing = await db.AppRoles.Select(r => r.Code).ToListAsync(ct);
        var missing = required.Except(existing, StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
        {
            db.AppRoles.AddRange(missing.Select(code => new AppRoleEntity { Code = code }));
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task EnsureReceptionistUserAsync(CancellationToken ct)
    {
        if (await db.AppUsers.AnyAsync(u => u.UserName.ToLower() == "reception01", ct))
            return;

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var receptionUser = new AppUserEntity
        {
            UserName = "reception01",
            FullName = "Lễ tân Minh Thư",
            Email = "reception01@careflow.vn",
            RoleCode = "Receptionist",
            AuthSubject = "local:reception01",
            IsEnabled = true,
            CreatedAtUtc = nowUtc.AddDays(-7)
        };
        receptionUser.PasswordHash = passwordHasher.HashPassword(receptionUser, DefaultPassword);
        db.AppUsers.Add(receptionUser);
        await db.SaveChangesAsync(ct);
    }
}
