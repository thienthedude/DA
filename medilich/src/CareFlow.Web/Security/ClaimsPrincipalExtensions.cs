using System.Security.Claims;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Domain;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace CareFlow.Web.Security;

public static class ClaimsPrincipalExtensions
{
    public const string DoctorIdClaim = "careflow:doctor_id";
    public const string PatientIdClaim = "careflow:patient_id";
    public const string FullNameClaim = "careflow:full_name";

    public static ClaimsPrincipal BuildPrincipal(AuthenticatedUserDto user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName),
            new(ClaimTypes.Role, user.RoleCode),
            new(FullNameClaim, string.IsNullOrWhiteSpace(user.FullName) ? user.UserName : user.FullName)
        };

        if (!string.IsNullOrWhiteSpace(user.Email)) claims.Add(new Claim(ClaimTypes.Email, user.Email));
        if (user.DoctorId.HasValue) claims.Add(new Claim(DoctorIdClaim, user.DoctorId.Value.ToString()));
        if (user.PatientId.HasValue) claims.Add(new Claim(PatientIdClaim, user.PatientId.Value.ToString()));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    public static ActorContext? ToActorContext(this ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true) return null;
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return null;

        var userName = principal.Identity.Name ?? "";
        var fullName = principal.FindFirstValue(FullNameClaim) ?? userName;
        var roleStr = principal.FindFirstValue(ClaimTypes.Role) ?? "Patient";
        var role = Enum.TryParse<UserRole>(roleStr, ignoreCase: true, out var parsed) ? parsed : UserRole.Patient;

        int? doctorId = int.TryParse(principal.FindFirstValue(DoctorIdClaim), out var did) ? did : null;
        int? patientId = int.TryParse(principal.FindFirstValue(PatientIdClaim), out var pid) ? pid : null;

        return new ActorContext(userId, userName, fullName, role, doctorId, patientId);
    }

    public static bool IsFrontDesk(this ClaimsPrincipal? principal) =>
        principal?.IsInRole("Admin") == true || principal?.IsInRole("Receptionist") == true;

    public static bool IsReceptionist(this ClaimsPrincipal? principal) =>
        principal?.IsInRole("Receptionist") == true;

    public static bool IsStaff(this ClaimsPrincipal? principal) =>
        principal?.IsInRole("Admin") == true
        || principal?.IsInRole("Receptionist") == true
        || principal?.IsInRole("Doctor") == true;

    public static string GetDisplayName(this ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(FullNameClaim) ?? principal?.Identity?.Name ?? "Người dùng";

    public static string GetRoleLabel(this ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(ClaimTypes.Role) switch
        {
            "Admin" => "Quản trị viên",
            "Receptionist" => "Lễ tân",
            "Doctor" => "Bác sĩ",
            "Patient" => "Bệnh nhân",
            _ => "Khách"
        };

    public static string GetAvatarInitial(this ClaimsPrincipal? principal) =>
        GetDisplayName(principal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(w => w.Length > 0 && char.IsLetter(w[0]))?[0]
            .ToString().ToUpperInvariant() ?? "U";
}
