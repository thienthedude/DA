using System.Data;
using System.Globalization;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.Realtime;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class ClinicAdminUseCase(
    CareFlowDbContext db,
    KeyedAsyncLock keyedLock,
    IPasswordHasher<AppUserEntity> passwordHasher,
    IRealtimeNotifier realtime,
    TimeProvider clock) : IClinicAdminUseCase
{
    public async Task<IReadOnlyList<SpecialtyDto>> GetSpecialtiesAsync(CancellationToken ct = default)
    {
        var list = await db.Specialties.AsNoTracking().Include(s => s.Doctors).OrderBy(s => s.Id).ToListAsync(ct);
        return list.Select(s => new SpecialtyDto(s.Id, s.Name, s.Code, s.Description, s.IconKey, s.Doctors.Count, s.ConcurrencyStamp)).ToArray();
    }

    public async Task<AppResult> CreateSpecialtyAsync(ActorContext actor, SaveSpecialtyCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý chuyên khoa.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Tên chuyên khoa không được để trống.");
        if (await db.Specialties.AnyAsync(s => s.Name.ToLower() == name.ToLower(), ct))
            return AppResult.Fail(AppErrorCode.Conflict, "Tên chuyên khoa đã tồn tại.");

        var entity = new SpecialtyEntity
        {
            Name = name,
            Code = string.IsNullOrWhiteSpace(cmd.Code) ? name[..Math.Min(3, name.Length)].ToUpperInvariant() : cmd.Code.Trim().ToUpperInvariant(),
            Description = (cmd.Description ?? "").Trim(),
            IconKey = string.IsNullOrWhiteSpace(cmd.IconKey) ? "stethoscope" : cmd.IconKey.Trim()
        };
        db.Specialties.Add(entity);
        WriteAudit(actor, "SPECIALTY_CREATED", "Specialty", entity.Code, $"Thêm chuyên khoa {entity.Name}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entity.Id);
    }

    public async Task<AppResult> UpdateSpecialtyAsync(ActorContext actor, int id, SaveSpecialtyCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý chuyên khoa.");

        var entity = await db.Specialties.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy chuyên khoa.");
        if (!string.IsNullOrWhiteSpace(cmd.ExpectedConcurrencyStamp) && entity.ConcurrencyStamp != cmd.ExpectedConcurrencyStamp)
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Chuyên khoa này vừa được cập nhật bởi người khác. Vui lòng tải lại.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Tên chuyên khoa không được để trống.");
        if (await db.Specialties.AnyAsync(s => s.Id != id && s.Name.ToLower() == name.ToLower(), ct))
            return AppResult.Fail(AppErrorCode.Conflict, "Tên chuyên khoa đã tồn tại.");

        entity.Name = name;
        entity.Code = string.IsNullOrWhiteSpace(cmd.Code) ? entity.Code : cmd.Code.Trim().ToUpperInvariant();
        entity.Description = (cmd.Description ?? "").Trim();
        entity.IconKey = string.IsNullOrWhiteSpace(cmd.IconKey) ? entity.IconKey : cmd.IconKey.Trim();
        entity.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        WriteAudit(actor, "SPECIALTY_UPDATED", "Specialty", entity.Code, $"Cập nhật chuyên khoa {entity.Name}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entity.Id);
    }

    public async Task<AppResult> DeleteSpecialtyAsync(ActorContext actor, int id, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý chuyên khoa.");

        var entity = await db.Specialties.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy chuyên khoa.");
        if (await db.Doctors.AnyAsync(d => d.SpecialtyId == id, ct))
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Không thể xóa chuyên khoa đang có bác sĩ trực thuộc.");

        db.Specialties.Remove(entity);
        WriteAudit(actor, "SPECIALTY_DELETED", "Specialty", entity.Code, $"Xóa chuyên khoa {entity.Name}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(id);
    }

    public async Task<IReadOnlyList<DoctorDto>> GetDoctorsAsync(int? specialtyId = null, CancellationToken ct = default)
    {
        var q = db.Doctors.AsNoTracking().Include(d => d.Specialty).Include(d => d.UserAccount).AsQueryable();
        if (specialtyId.HasValue) q = q.Where(d => d.SpecialtyId == specialtyId.Value);
        var list = await q.OrderBy(d => d.SpecialtyId).ThenBy(d => d.Id).ToListAsync(ct);
        return list.Select(d => new DoctorDto(d.Id, d.SpecialtyId, d.Specialty.Name, d.Name, d.Title, d.YearsExperience, d.ClinicRoom, d.Bio, d.IsActive, d.UserAccount?.UserName, d.ConcurrencyStamp)).ToArray();
    }

    public async Task<AppResult> CreateDoctorAsync(ActorContext actor, SaveDoctorCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý hồ sơ bác sĩ.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Họ tên bác sĩ không được để trống.");
        if (!await db.Specialties.AnyAsync(s => s.Id == cmd.SpecialtyId, ct))
            return AppResult.Fail(AppErrorCode.NotFound, "Chuyên khoa được chọn không tồn tại.");

        if (!string.IsNullOrWhiteSpace(cmd.NewUserName))
        {
            var uname = cmd.NewUserName.Trim();
            if (await db.AppUsers.AnyAsync(u => u.UserName.ToLower() == uname.ToLower(), ct))
                return AppResult.Fail(AppErrorCode.Conflict, "Tên tài khoản bác sĩ đã tồn tại.");
            if (string.IsNullOrWhiteSpace(cmd.NewPassword) || cmd.NewPassword.Length < 6)
                return AppResult.Fail(AppErrorCode.Validation, "Mật khẩu tài khoản bác sĩ phải từ 6 ký tự trở lên.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doctor = new DoctorEntity
        {
            SpecialtyId = cmd.SpecialtyId,
            Name = name,
            Title = string.IsNullOrWhiteSpace(cmd.Title) ? "Bác sĩ chuyên khoa" : cmd.Title.Trim(),
            YearsExperience = Math.Clamp(cmd.YearsExperience, 0, 60),
            ClinicRoom = string.IsNullOrWhiteSpace(cmd.ClinicRoom) ? "P.101" : cmd.ClinicRoom.Trim(),
            Bio = (cmd.Bio ?? "").Trim(),
            IsActive = cmd.IsActive
        };
        db.Doctors.Add(doctor);
        await db.SaveChangesAsync(ct);

        if (!string.IsNullOrWhiteSpace(cmd.NewUserName))
        {
            var uname = cmd.NewUserName.Trim();
            var user = new AppUserEntity
            {
                UserName = uname, FullName = doctor.Name, Email = $"{uname}@careflow.vn",
                RoleCode = "Doctor", DoctorId = doctor.Id, AuthSubject = $"local:{uname.ToLowerInvariant()}",
                IsEnabled = true, CreatedAtUtc = clock.GetUtcNow().UtcDateTime
            };
            user.PasswordHash = passwordHasher.HashPassword(user, cmd.NewPassword!);
            db.AppUsers.Add(user);
        }

        WriteAudit(actor, "DOCTOR_CREATED", "Doctor", $"DOC-{doctor.Id}", $"Thêm bác sĩ {doctor.Name} ({doctor.ClinicRoom})");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return AppResult.Ok(doctor.Id);
    }

    public async Task<AppResult> UpdateDoctorAsync(ActorContext actor, int id, SaveDoctorCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý hồ sơ bác sĩ.");

        var doctor = await db.Doctors.Include(d => d.UserAccount).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doctor is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy bác sĩ.");
        if (!string.IsNullOrWhiteSpace(cmd.ExpectedConcurrencyStamp) && doctor.ConcurrencyStamp != cmd.ExpectedConcurrencyStamp)
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Hồ sơ bác sĩ này vừa được người khác cập nhật. Vui lòng tải lại.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Họ tên bác sĩ không được để trống.");
        if (!await db.Specialties.AnyAsync(s => s.Id == cmd.SpecialtyId, ct))
            return AppResult.Fail(AppErrorCode.NotFound, "Chuyên khoa không tồn tại.");

        doctor.SpecialtyId = cmd.SpecialtyId;
        doctor.Name = name;
        doctor.Title = string.IsNullOrWhiteSpace(cmd.Title) ? "Bác sĩ chuyên khoa" : cmd.Title.Trim();
        doctor.YearsExperience = Math.Clamp(cmd.YearsExperience, 0, 60);
        doctor.ClinicRoom = string.IsNullOrWhiteSpace(cmd.ClinicRoom) ? doctor.ClinicRoom : cmd.ClinicRoom.Trim();
        doctor.Bio = (cmd.Bio ?? "").Trim();
        doctor.IsActive = cmd.IsActive;
        doctor.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        if (doctor.UserAccount is not null) doctor.UserAccount.FullName = doctor.Name;

        WriteAudit(actor, "DOCTOR_UPDATED", "Doctor", $"DOC-{doctor.Id}", $"Cập nhật bác sĩ {doctor.Name} (Hoạt động: {doctor.IsActive})");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(doctor.Id);
    }

    public async Task<IReadOnlyList<PatientDto>> GetPatientsAsync(string? q = null, int maxTake = 200, CancellationToken ct = default)
    {
        var list = await db.Patients.AsNoTracking().Include(p => p.Visits).Include(p => p.UserAccount)
            .OrderByDescending(p => p.Id).ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            list = list.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Phone.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Email.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return list.Take(maxTake).Select(p => new PatientDto(
            p.Id, p.Name, p.DateOfBirth, p.Gender, p.Phone, p.Email, p.Address, p.Notes,
            p.Visits.Count, p.Visits.Count(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress),
            p.UserAccount?.UserName, p.ConcurrencyStamp)).ToArray();
    }

    public async Task<AppResult<Patient360Dto>> GetPatient360Async(int patientId, CancellationToken ct = default)
    {
        var p = await db.Patients.AsNoTracking()
            .Include(x => x.UserAccount)
            .Include(x => x.Visits).ThenInclude(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(x => x.Visits).ThenInclude(v => v.Shift)
            .FirstOrDefaultAsync(x => x.Id == patientId, ct);

        if (p is null) return AppResult<Patient360Dto>.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ bệnh nhân.");

        var dto = new PatientDto(
            p.Id, p.Name, p.DateOfBirth, p.Gender, p.Phone, p.Email, p.Address, p.Notes,
            p.Visits.Count, p.Visits.Count(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress),
            p.UserAccount?.UserName, p.ConcurrencyStamp);

        var visits = p.Visits
            .OrderByDescending(v => v.Start)
            .Take(30)
            .Select(v => new VisitDetailDto(
                v.Id, v.BookingCode, p.Id, p.Name, p.Phone, p.Gender, p.DateOfBirth,
                v.DoctorId, v.Doctor.Name, v.Doctor.Title, v.Doctor.SpecialtyId, v.Doctor.Specialty.Name, v.ShiftId,
                string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom,
                v.Start, v.End, v.PreferredAt, v.Status, v.Reason, v.CancelReason, v.MatchScore,
                BookingPolicy.ToVietnamTime(v.CreatedAtUtc),
                BookingPolicy.ToVietnamTime(v.UpdatedAtUtc),
                v.ConcurrencyStamp,
                v.CheckedInAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.CheckedInAtUtc.Value) : null,
                v.QueueNumber, v.Rating, v.RatingComment,
                v.StartedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.StartedAtUtc.Value) : null,
                v.CompletedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.CompletedAtUtc.Value) : null,
                v.Diagnosis, v.DoctorAdvice, v.FollowUpDate))
            .ToArray();

        return AppResult<Patient360Dto>.Ok(new Patient360Dto(
            dto,
            p.Visits.Count(v => v.Status == VisitStatus.Confirmed),
            p.Visits.Count(v => v.Status == VisitStatus.Pending),
            p.Visits.Count(v => v.Status == VisitStatus.Cancelled),
            p.Visits.Count(v => v.CheckedInAtUtc.HasValue),
            visits));
    }

    public async Task<AppResult> CreatePatientAsync(ActorContext actor, SavePatientCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Receptionist))
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên hoặc Lễ tân mới có quyền thêm hồ sơ bệnh nhân.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Họ tên bệnh nhân không được để trống.");

        var entity = new PatientEntity
        {
            Name = name, DateOfBirth = cmd.DateOfBirth,
            Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim(),
            Phone = (cmd.Phone ?? "").Trim(), Email = (cmd.Email ?? "").Trim(),
            Address = (cmd.Address ?? "").Trim(), Notes = (cmd.Notes ?? "").Trim()
        };
        db.Patients.Add(entity);
        await db.SaveChangesAsync(ct);
        WriteAudit(actor, "PATIENT_CREATED", "Patient", $"PAT-{entity.Id}", $"Thêm hồ sơ bệnh nhân {entity.Name}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entity.Id);
    }

    public async Task<AppResult> UpdatePatientAsync(ActorContext actor, int id, SavePatientCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Receptionist))
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên hoặc Lễ tân mới có quyền cập nhật hồ sơ bệnh nhân.");

        var entity = await db.Patients.Include(p => p.UserAccount).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy bệnh nhân.");
        if (!string.IsNullOrWhiteSpace(cmd.ExpectedConcurrencyStamp) && entity.ConcurrencyStamp != cmd.ExpectedConcurrencyStamp)
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Hồ sơ bệnh nhân này vừa được người khác cập nhật. Vui lòng tải lại.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return AppResult.Fail(AppErrorCode.Validation, "Họ tên bệnh nhân không được để trống.");

        entity.Name = name;
        entity.DateOfBirth = cmd.DateOfBirth;
        entity.Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim();
        entity.Phone = (cmd.Phone ?? "").Trim();
        entity.Email = (cmd.Email ?? "").Trim();
        entity.Address = (cmd.Address ?? "").Trim();
        entity.Notes = (cmd.Notes ?? "").Trim();
        entity.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        if (entity.UserAccount is not null)
        {
            entity.UserAccount.FullName = entity.Name;
            entity.UserAccount.Email = entity.Email;
        }

        WriteAudit(actor, "PATIENT_UPDATED", "Patient", $"PAT-{entity.Id}", $"Cập nhật hồ sơ bệnh nhân {entity.Name}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entity.Id);
    }

    public async Task<IReadOnlyList<ShiftDetailDto>> GetShiftsAsync(int? doctorId, DateOnly fromDay, int maxTake = 150, CancellationToken ct = default)
    {
        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var q = db.Shifts.AsNoTracking()
            .Include(s => s.Doctor).ThenInclude(d => d.Specialty)
            .Include(s => s.Visits)
            .Where(s => s.Start >= startDt);
        if (doctorId.HasValue) q = q.Where(s => s.DoctorId == doctorId.Value);

        var list = await q.OrderBy(s => s.Start).ThenBy(s => s.DoctorId).Take(maxTake).ToListAsync(ct);
        return list.Select(s =>
        {
            int cap = s.DurationMinutes > 0 ? (int)((s.End - s.Start).TotalMinutes / s.DurationMinutes) : 0;
            int act = s.Visits.Count(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress);
            return new ShiftDetailDto(s.Id, s.DoctorId, s.Doctor.Name, s.Doctor.Specialty.Name,
                s.Start, s.End, s.DurationMinutes, s.ClinicRoom, cap, act, s.Visits.Count, s.ConcurrencyStamp);
        }).ToArray();
    }

    public async Task<AppResult> CreateShiftAsync(ActorContext actor, SaveShiftCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor)) return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên hoặc Bác sĩ mới có quyền tạo ca làm việc.");
        int doctorId = actor.Role == UserRole.Doctor ? (actor.DoctorId ?? 0) : cmd.DoctorId;
        if (actor.Role == UserRole.Doctor && cmd.DoctorId != 0 && cmd.DoctorId != doctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ có thể tạo ca làm việc cho chính mình.");

        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy bác sĩ.");

        var start = cmd.Day.ToDateTime(cmd.StartTime);
        var end = cmd.Day.ToDateTime(cmd.EndTime);
        if (!BookingPolicy.IsValidShift(start, end, cmd.DurationMinutes))
            return AppResult.Fail(AppErrorCode.Validation, "Giờ bắt đầu phải nhỏ hơn giờ kết thúc trong cùng ngày, thời lượng tối thiểu 5 phút.");

        using var _ = await keyedLock.AcquireAsync([$"doctor:{doctorId}"], ct);
        if (await db.Shifts.AnyAsync(s => s.DoctorId == doctorId && s.Start < end && s.End > start, ct))
            return AppResult.Fail(AppErrorCode.Conflict, "Ca làm việc bị chồng lấn với một ca khác của bác sĩ này.");

        var shift = new ShiftEntity
        {
            DoctorId = doctorId,
            Start = DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
            End = DateTime.SpecifyKind(end, DateTimeKind.Unspecified),
            DurationMinutes = cmd.DurationMinutes,
            ClinicRoom = string.IsNullOrWhiteSpace(cmd.ClinicRoom) ? doctor.ClinicRoom : cmd.ClinicRoom.Trim()
        };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync(ct);

        WriteAudit(actor, "SHIFT_CREATED", "Shift", $"SH-{shift.Id}", $"Tạo ca {doctor.Name}: {start:HH:mm}-{end:HH:mm dd/MM/yyyy}");
        await db.SaveChangesAsync(ct);
        await PublishShiftEventAsync("SHIFT_CREATED", doctorId, start, actor, $"Mở thêm ca khám {doctor.Name} ({start:HH:mm dd/MM})", ct);
        return AppResult.Ok(shift.Id);
    }

    public async Task<AppResult<BulkShiftResult>> CreateBulkShiftsAsync(ActorContext actor, BulkShiftCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor)) return AppResult<BulkShiftResult>.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên hoặc Bác sĩ mới có quyền thực hiện thao tác này.");
        int doctorId = actor.Role == UserRole.Doctor ? (actor.DoctorId ?? 0) : cmd.DoctorId;
        if (actor.Role == UserRole.Doctor && cmd.DoctorId != 0 && cmd.DoctorId != doctorId)
            return AppResult<BulkShiftResult>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ có thể tạo ca làm việc cho chính mình.");
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return AppResult<BulkShiftResult>.Fail(AppErrorCode.NotFound, "Không tìm thấy bác sĩ.");
        if (cmd.ToDay < cmd.FromDay || cmd.ToDay.DayNumber - cmd.FromDay.DayNumber > 31)
            return AppResult<BulkShiftResult>.Fail(AppErrorCode.Validation, "Khoảng ngày tạo ca hàng loạt tối đa 31 ngày.");
        if (cmd.DaysOfWeek.Length == 0)
            return AppResult<BulkShiftResult>.Fail(AppErrorCode.Validation, "Vui lòng chọn ít nhất một thứ trong tuần.");
        if (!BookingPolicy.IsValidShift(cmd.FromDay.ToDateTime(cmd.StartTime), cmd.FromDay.ToDateTime(cmd.EndTime), cmd.DurationMinutes))
            return AppResult<BulkShiftResult>.Fail(AppErrorCode.Validation, "Khung giờ hoặc thời lượng khám không hợp lệ.");

        using var _ = await keyedLock.AcquireAsync([$"doctor:{doctorId}"], ct);
        var rangeStart = cmd.FromDay.ToDateTime(TimeOnly.MinValue);
        var rangeEnd = cmd.ToDay.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var existing = await db.Shifts.AsNoTracking()
            .Where(s => s.DoctorId == doctorId && s.Start >= rangeStart && s.Start < rangeEnd).ToListAsync(ct);

        int created = 0, skipped = 0;
        var selectedDays = cmd.DaysOfWeek.ToHashSet();
        var toAdd = new List<ShiftEntity>();

        for (var day = cmd.FromDay; day <= cmd.ToDay; day = day.AddDays(1))
        {
            if (!selectedDays.Contains((int)day.DayOfWeek)) continue;
            var start = DateTime.SpecifyKind(day.ToDateTime(cmd.StartTime), DateTimeKind.Unspecified);
            var end = DateTime.SpecifyKind(day.ToDateTime(cmd.EndTime), DateTimeKind.Unspecified);
            bool overlap = existing.Any(s => BookingPolicy.HasOverlap(s.Start, s.End, start, end))
                || toAdd.Any(s => BookingPolicy.HasOverlap(s.Start, s.End, start, end));
            if (overlap) { skipped++; continue; }

            toAdd.Add(new ShiftEntity
            {
                DoctorId = doctorId, Start = start, End = end, DurationMinutes = cmd.DurationMinutes,
                ClinicRoom = string.IsNullOrWhiteSpace(cmd.ClinicRoom) ? doctor.ClinicRoom : cmd.ClinicRoom.Trim()
            });
            created++;
        }

        if (toAdd.Count > 0)
        {
            db.Shifts.AddRange(toAdd);
            WriteAudit(actor, "SHIFT_BULK_CREATED", "Shift", $"DOC-{doctorId}", $"Tạo hàng loạt {created} ca cho {doctor.Name} (bỏ qua {skipped} trùng)");
            await db.SaveChangesAsync(ct);
            await PublishShiftEventAsync("SHIFT_CREATED", doctorId, toAdd[0].Start, actor, $"Mở {created} ca khám mới cho {doctor.Name}", ct);
        }

        return AppResult<BulkShiftResult>.Ok(new BulkShiftResult(created, skipped));
    }

    public async Task<AppResult> UpdateShiftAsync(ActorContext actor, int shiftId, SaveShiftCommand cmd, CancellationToken ct = default)
    {
        var meta = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (meta is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy ca làm việc.");
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor)) return AppResult.Fail(AppErrorCode.Forbidden, "Không có quyền sửa ca làm việc.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được sửa ca làm việc của chính mình.");

        var newStart = DateTime.SpecifyKind(cmd.Day.ToDateTime(cmd.StartTime), DateTimeKind.Unspecified);
        var newEnd = DateTime.SpecifyKind(cmd.Day.ToDateTime(cmd.EndTime), DateTimeKind.Unspecified);

        using var _ = await keyedLock.AcquireAsync([$"doctor:{meta.DoctorId}"], ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await AcquireSqlServerDoctorLockAsync(meta.DoctorId, ct);

        var shift = await db.Shifts.Include(s => s.Visits).FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null) { await tx.RollbackAsync(ct); return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy ca làm việc."); }

        if (!string.IsNullOrWhiteSpace(cmd.ExpectedConcurrencyStamp) && shift.ConcurrencyStamp != cmd.ExpectedConcurrencyStamp)
        {
            await tx.RollbackAsync(ct);
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Ca làm việc vừa được người khác cập nhật trước đó. Vui lòng tải lại.");
        }

        var policy = BookingPolicy.CanUpdateShift(new Shift(shift.DoctorId, newStart, newEnd, cmd.DurationMinutes, shift.Id, cmd.ClinicRoom),
            shift.Visits.Select(v => v.ToDomain()).ToArray());
        if (!policy.Allowed) { await tx.RollbackAsync(ct); return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!); }

        if (await db.Shifts.AnyAsync(s => s.Id != shift.Id && s.DoctorId == shift.DoctorId && s.Start < newEnd && s.End > newStart, ct))
        {
            await tx.RollbackAsync(ct);
            return AppResult.Fail(AppErrorCode.Conflict, "Khung giờ ca mới bị chồng lấn với một ca khác của bác sĩ.");
        }

        shift.Start = newStart;
        shift.End = newEnd;
        shift.DurationMinutes = cmd.DurationMinutes;
        shift.ClinicRoom = string.IsNullOrWhiteSpace(cmd.ClinicRoom) ? shift.ClinicRoom : cmd.ClinicRoom.Trim();
        shift.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        WriteAudit(actor, "SHIFT_UPDATED", "Shift", $"SH-{shift.Id}", $"Cập nhật ca #{shift.Id}: {newStart:HH:mm}-{newEnd:HH:mm dd/MM/yyyy}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await PublishShiftEventAsync("SHIFT_UPDATED", shift.DoctorId, shift.Start, actor, $"Cập nhật ca làm việc ({shift.Start:dd/MM})", ct);
        return AppResult.Ok(shift.Id);
    }

    public async Task<AppResult> DeleteShiftAsync(ActorContext actor, int shiftId, CancellationToken ct = default)
    {
        var meta = await db.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (meta is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy ca làm việc.");
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor)) return AppResult.Fail(AppErrorCode.Forbidden, "Không có quyền xóa ca làm việc.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được xóa ca làm việc của chính mình.");

        using var _ = await keyedLock.AcquireAsync([$"doctor:{meta.DoctorId}"], ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await AcquireSqlServerDoctorLockAsync(meta.DoctorId, ct);

        var shift = await db.Shifts.Include(s => s.Visits).FirstOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null) { await tx.RollbackAsync(ct); return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy ca làm việc."); }

        var policy = BookingPolicy.CanDeleteShift(shift.Visits.Select(v => v.ToDomain()).ToArray());
        if (!policy.Allowed) { await tx.RollbackAsync(ct); return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!); }
        if (shift.Visits.Count > 0)
        {
            await tx.RollbackAsync(ct);
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Ca làm việc này có lưu vết lịch sử hẹn đã hủy nên được giữ lại để đối chiếu báo cáo.");
        }

        var docId = shift.DoctorId;
        var start = shift.Start;
        db.Shifts.Remove(shift);
        WriteAudit(actor, "SHIFT_DELETED", "Shift", $"SH-{shiftId}", $"Xóa ca #{shiftId} ({start:HH:mm dd/MM/yyyy})");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await PublishShiftEventAsync("SHIFT_DELETED", docId, start, actor, $"Đã gỡ bỏ ca trống ({start:HH:mm dd/MM})", ct);
        return AppResult.Ok(shiftId);
    }

    public async Task<IReadOnlyList<AppUserDto>> GetUsersAsync(string roleFilter = "all", string? q = null, CancellationToken ct = default)
    {
        var query = db.AppUsers.AsNoTracking().AsQueryable();
        if (roleFilter is "Admin" or "Doctor" or "Patient" or "Receptionist") query = query.Where(u => u.RoleCode == roleFilter);
        var list = await query.OrderBy(u => u.RoleCode).ThenBy(u => u.UserName).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            list = list.Where(u =>
                u.UserName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                u.FullName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                u.Email.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return list.Select(u => new AppUserDto(u.Id, u.UserName, u.FullName, u.Email, u.RoleCode, u.IsEnabled, BookingPolicy.ToVietnamTime(u.CreatedAtUtc))).ToArray();
    }

    public async Task<AppResult> ToggleUserEnabledAsync(ActorContext actor, int userId, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin) return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền quản lý tài khoản người dùng.");
        if (actor.UserId == userId) return AppResult.Fail(AppErrorCode.PolicyViolation, "Không thể tự khóa tài khoản quản trị đang đăng nhập.");
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy tài khoản.");

        user.IsEnabled = !user.IsEnabled;
        WriteAudit(actor, "USER_TOGGLED", "AppUser", user.UserName, $"{(user.IsEnabled ? "Mở khóa" : "Tạm khóa")} tài khoản {user.UserName}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(user.Id);
    }

    public async Task<AppResult> ResetUserPasswordAsync(ActorContext actor, int userId, string newPassword, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin) return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên mới có quyền đặt lại mật khẩu người dùng.");
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
            return AppResult.Fail(AppErrorCode.Validation, "Mật khẩu mới phải từ 6 ký tự trở lên.");
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy tài khoản.");

        user.PasswordHash = passwordHasher.HashPassword(user, newPassword);
        WriteAudit(actor, "USER_PASSWORD_RESET", "AppUser", user.UserName, $"Đặt lại mật khẩu cho tài khoản {user.UserName}");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(user.Id);
    }

    private async Task AcquireSqlServerDoctorLockAsync(int doctorId, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT Id FROM careflow.Doctor WITH (UPDLOCK, HOLDLOCK) WHERE Id = {doctorId}", ct);
    }

    private void WriteAudit(ActorContext actor, string action, string entityType, string entityRef, string summary)
    {
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = action,
            EntityType = entityType,
            EntityRef = entityRef,
            Summary = summary
        });
    }

    private Task PublishShiftEventAsync(string eventType, int doctorId, DateTime start, ActorContext actor, string summary, CancellationToken ct)
    {
        var utcNow = clock.GetUtcNow();
        return realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            eventType, doctorId, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            null, actor.FullName, actor.Role.ToString(), summary,
            BookingPolicy.ToVietnamNow(utcNow), utcNow.ToUnixTimeMilliseconds()), ct);
    }
}
