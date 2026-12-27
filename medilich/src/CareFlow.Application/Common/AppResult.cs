using CareFlow.Domain;

namespace CareFlow.Application.Common;

public enum AppErrorCode
{
    None,
    Validation,
    NotFound,
    Forbidden,
    Conflict,
    ConcurrencyConflict,
    PolicyViolation,
    RateLimited
}

public sealed record ActorContext(
    int UserId,
    string UserName,
    string FullName,
    UserRole Role,
    int? DoctorId = null,
    int? PatientId = null);

public sealed record AppResult(
    bool Success,
    AppErrorCode ErrorCode = AppErrorCode.None,
    string? ErrorMessage = null,
    int? EntityId = null)
{
    public static AppResult Ok(int? entityId = null) => new(true, AppErrorCode.None, null, entityId);
    public static AppResult Fail(AppErrorCode code, string message) => new(false, code, message);
}

public sealed record AppResult<T>(
    bool Success,
    T? Value = default,
    AppErrorCode ErrorCode = AppErrorCode.None,
    string? ErrorMessage = null)
{
    public static AppResult<T> Ok(T value) => new(true, value, AppErrorCode.None, null);
    public static AppResult<T> Fail(AppErrorCode code, string message) => new(false, default, code, message);
}
