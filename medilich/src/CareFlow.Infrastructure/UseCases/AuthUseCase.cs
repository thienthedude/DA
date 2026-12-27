using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Data;
using CareFlow.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class AuthUseCase(
    CareFlowDbContext db,
    IPasswordHasher<AppUserEntity> passwordHasher,
    TimeProvider clock,
    LoginAttemptGuard? loginGuard = null) : IAuthUseCase
{
    public async Task<AppResult<AuthenticatedUserDto>> AuthenticateAsync(
        string userName,
        string password,
        string? clientKey = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Vui lòng nhập đầy đủ tên đăng nhập và mật khẩu.");

        var normalized = userName.Trim();
        var userKey = $"user:{normalized.ToLowerInvariant()}";
        var ipKey = string.IsNullOrWhiteSpace(clientKey) ? null : $"ip:{clientKey.Trim()}";

        if (loginGuard is not null)
        {
            var userLock = loginGuard.CheckLocked(userKey);
            if (userLock.IsLocked)
            {
                int mins = Math.Max(1, (int)Math.Ceiling(userLock.Remaining.TotalMinutes));
                return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Forbidden,
                    $"Tài khoản đang tạm khóa do đăng nhập sai nhiều lần. Vui lòng thử lại sau khoảng {mins} phút.");
            }

            if (ipKey is not null)
            {
                var ipLock = loginGuard.CheckLocked(ipKey);
                if (ipLock.IsLocked)
                {
                    int mins = Math.Max(1, (int)Math.Ceiling(ipLock.Remaining.TotalMinutes));
                    return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Forbidden,
                        $"Phiên truy cập tạm thời bị giới hạn do đăng nhập sai nhiều lần. Vui lòng thử lại sau {mins} phút.");
                }
            }
        }

        var user = await db.AppUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName.ToLower() == normalized.ToLower(), ct);

        if (user is null)
        {
            await RecordAuthFailureAsync(normalized, userKey, ipKey, ct);
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Tên đăng nhập hoặc mật khẩu không đúng.");
        }
        if (!user.IsEnabled)
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Forbidden, "Tài khoản này đang bị tạm khóa. Vui lòng liên hệ quản trị viên.");
        if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
            passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
        {
            var lockedNow = await RecordAuthFailureAsync(user.UserName, userKey, ipKey, ct);
            if (lockedNow)
            {
                return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Forbidden,
                    "Bạn đã nhập sai mật khẩu quá 5 lần liên tiếp. Tài khoản tạm khóa 5 phút để bảo vệ an toàn.");
            }
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Tên đăng nhập hoặc mật khẩu không đúng.");
        }

        loginGuard?.Reset(userKey);
        if (ipKey is not null) loginGuard?.Reset(ipKey);
        return AppResult<AuthenticatedUserDto>.Ok(MapAuth(user));
    }

    private async Task<bool> RecordAuthFailureAsync(string userName, string userKey, string? ipKey, CancellationToken ct)
    {
        if (loginGuard is null) return false;
        bool userLocked = loginGuard.RecordFailure(userKey);
        bool ipLocked = ipKey is not null && loginGuard.RecordFailure(ipKey);
        if (userLocked || ipLocked)
        {
            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
                ActorUserName = userName,
                ActorRole = "Anonymous",
                Action = "LOGIN_LOCKED",
                EntityType = "Security",
                EntityRef = userName,
                Summary = $"Tạm khóa đăng nhập 5 phút sau 5 lần sai liên tiếp (Tài khoản: {userName})"
            });
            await db.SaveChangesAsync(ct);
            return true;
        }
        return false;
    }

    public async Task<AppResult<AuthenticatedUserDto>> RegisterPatientAsync(RegisterPatientCommand cmd, CancellationToken ct = default)
    {
        var userName = (cmd.UserName ?? "").Trim();
        var fullName = (cmd.FullName ?? "").Trim();
        if (userName.Length < 3 || userName.Length > 60)
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Tên đăng nhập phải từ 3 đến 60 ký tự.");
        if (string.IsNullOrWhiteSpace(cmd.Password) || cmd.Password.Length < 6)
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Mật khẩu phải có tối thiểu 6 ký tự.");
        if (string.IsNullOrWhiteSpace(fullName))
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Vui lòng nhập họ và tên bệnh nhân.");

        if (await db.AppUsers.AnyAsync(u => u.UserName.ToLower() == userName.ToLower(), ct))
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Conflict, "Tên đăng nhập này đã tồn tại. Vui lòng chọn tên khác.");

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var patient = new PatientEntity
        {
            Name = fullName,
            DateOfBirth = cmd.DateOfBirth,
            Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim(),
            Phone = (cmd.Phone ?? "").Trim(),
            Email = (cmd.Email ?? "").Trim(),
            Address = (cmd.Address ?? "").Trim(),
            Notes = ""
        };
        db.Patients.Add(patient);
        await db.SaveChangesAsync(ct);

        var user = new AppUserEntity
        {
            UserName = userName,
            FullName = fullName,
            Email = patient.Email,
            RoleCode = "Patient",
            PatientId = patient.Id,
            AuthSubject = $"local:{userName.ToLowerInvariant()}",
            IsEnabled = true,
            CreatedAtUtc = nowUtc
        };
        user.PasswordHash = passwordHasher.HashPassword(user, cmd.Password);
        db.AppUsers.Add(user);

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = nowUtc,
            ActorUserName = userName,
            ActorRole = "Patient",
            Action = "USER_REGISTERED",
            EntityType = "AppUser",
            EntityRef = userName,
            Summary = $"Đăng ký tài khoản bệnh nhân mới: {fullName}"
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return AppResult<AuthenticatedUserDto>.Ok(MapAuth(user));
    }

    public async Task<AppResult<UserProfileDto>> GetUserProfileAsync(ActorContext actor, CancellationToken ct = default)
    {
        var user = await db.AppUsers.AsNoTracking()
            .Include(u => u.Patient)
            .Include(u => u.Doctor).ThenInclude(d => d!.Specialty)
            .FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);

        if (user is null) return AppResult<UserProfileDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy tài khoản.");

        return AppResult<UserProfileDto>.Ok(new UserProfileDto(
            user.Id, user.UserName, user.RoleCode, user.FullName, user.Email,
            user.PatientId, user.Patient?.DateOfBirth, user.Patient?.Gender ?? "Khác",
            user.Patient?.Phone ?? "", user.Patient?.Address ?? "", user.Patient?.Notes ?? "",
            user.Doctor?.Title, user.Doctor?.Specialty?.Name, user.Doctor?.ClinicRoom, user.Doctor?.YearsExperience ?? 0));
    }

    public async Task<AppResult<AuthenticatedUserDto>> UpdateOwnProfileAsync(ActorContext actor, UpdateOwnProfileCommand cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.FullName))
            return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.Validation, "Họ và tên không được để trống.");

        var user = await db.AppUsers.Include(u => u.Patient).Include(u => u.Doctor).FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return AppResult<AuthenticatedUserDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy tài khoản.");

        user.FullName = cmd.FullName.Trim();
        user.Email = (cmd.Email ?? "").Trim();

        if (user.RoleEnum == UserRole.Patient && user.Patient is not null)
        {
            user.Patient.Name = user.FullName;
            user.Patient.DateOfBirth = cmd.DateOfBirth;
            user.Patient.Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim();
            user.Patient.Phone = (cmd.Phone ?? "").Trim();
            user.Patient.Email = user.Email;
            user.Patient.Address = (cmd.Address ?? "").Trim();
            user.Patient.Notes = (cmd.Notes ?? "").Trim();
            user.Patient.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        }
        else if (user.RoleEnum == UserRole.Doctor && user.Doctor is not null)
        {
            user.Doctor.Name = user.FullName;
            user.Doctor.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        }

        await db.SaveChangesAsync(ct);
        return AppResult<AuthenticatedUserDto>.Ok(MapAuth(user));
    }

    public async Task<AppResult> ChangePasswordAsync(ActorContext actor, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
            return AppResult.Fail(AppErrorCode.Validation, "Mật khẩu mới phải có tối thiểu 6 ký tự.");

        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct);
        if (user is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy tài khoản.");

        if (passwordHasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword ?? "") == PasswordVerificationResult.Failed)
            return AppResult.Fail(AppErrorCode.Validation, "Mật khẩu hiện tại không chính xác.");

        user.PasswordHash = passwordHasher.HashPassword(user, newPassword);
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(user.Id);
    }

    private static AuthenticatedUserDto MapAuth(AppUserEntity u) =>
        new(u.Id, u.UserName, u.FullName, u.Email, u.RoleCode, u.RoleEnum, u.DoctorId, u.PatientId);
}
