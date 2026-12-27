using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class AccountController(
    IAuthUseCase authUseCase,
    IFamilyUseCase familyUseCase,
    IWebHostEnvironment env) : Controller
{
    private const string DevDemoPassword = "CareFlow@123";

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectAfterLogin(User.ToActorContext()?.Role ?? UserRole.Patient, returnUrl);

        return View(new LoginViewModel { ReturnUrl = returnUrl, ShowDemoShortcuts = env.IsDevelopment() });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken ct)
    {
        model.ShowDemoShortcuts = env.IsDevelopment();
        if (!ModelState.IsValid) return View(model);

        var clientKey = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await authUseCase.AuthenticateAsync(model.UserName, model.Password, clientKey, ct);
        if (!result.Success || result.Value is null)
        {
            model.ErrorMessage = result.ErrorMessage ?? "Đăng nhập thất bại.";
            return View(model);
        }

        await SignInAsync(result.Value, model.RememberMe);
        TempData["ToastSuccess"] = $"Xin chào, {result.Value.FullName}!";
        return RedirectAfterLogin(result.Value.Role, model.ReturnUrl);
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> QuickDemoLogin(string account, string? returnUrl, CancellationToken ct)
    {
        if (!env.IsDevelopment()) return NotFound();

        string userName = (account ?? "").Trim().ToLowerInvariant() switch
        {
            "admin" => "admin",
            "doctor" or "doctor01" => "doctor01",
            "patient" or "patient01" => "patient01",
            "receptionist" or "reception" or "reception01" => "reception01",
            _ => ""
        };
        if (string.IsNullOrEmpty(userName)) return BadRequest();

        var result = await authUseCase.AuthenticateAsync(userName, DevDemoPassword, null, ct);
        if (!result.Success || result.Value is null)
        {
            TempData["ToastError"] = result.ErrorMessage ?? "Không thể đăng nhập tài khoản nhanh.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        await SignInAsync(result.Value, rememberMe: true);
        var roleLabel = result.Value.Role switch
        {
            UserRole.Admin => "Quản trị viên",
            UserRole.Receptionist => "Lễ tân",
            UserRole.Doctor => "Bác sĩ",
            _ => "Bệnh nhân"
        };
        TempData["ToastSuccess"] = $"Đã đăng nhập với vai trò {roleLabel} ({result.Value.FullName}).";
        return RedirectAfterLogin(result.Value.Role, returnUrl);
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Register(string? returnUrl = null) =>
        User.Identity?.IsAuthenticated == true
            ? RedirectAfterLogin(User.ToActorContext()?.Role ?? UserRole.Patient, returnUrl)
            : View(new RegisterViewModel { ReturnUrl = returnUrl });

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);

        var res = await authUseCase.RegisterPatientAsync(new RegisterPatientCommand(
            model.UserName, model.Password, model.FullName, model.Phone,
            model.Email, model.DateOfBirth, model.Gender, model.Address), ct);

        if (!res.Success || res.Value is null)
        {
            model.ErrorMessage = res.ErrorMessage;
            return View(model);
        }

        await SignInAsync(res.Value, rememberMe: true);
        TempData["ToastSuccess"] = "Tạo tài khoản CareFlow thành công!";
        return RedirectAfterLogin(UserRole.Patient, model.ReturnUrl);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["ToastInfo"] = "Bạn đã đăng xuất khỏi CareFlow.";
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction(nameof(Login));

        var res = await authUseCase.GetUserProfileAsync(actor, ct);
        if (!res.Success || res.Value is null) return RedirectToAction(nameof(Login));
        return View(res.Value);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize]
    public async Task<IActionResult> UpdateProfile(
        string fullName, DateOnly? dateOfBirth, string gender, string phone, string email, string address, string notes, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction(nameof(Login));

        var res = await authUseCase.UpdateOwnProfileAsync(actor,
            new UpdateOwnProfileCommand(fullName, dateOfBirth, gender, phone, email, address, notes), ct);

        if (res.Success && res.Value is not null)
        {
            await SignInAsync(res.Value, rememberMe: true);
            TempData["ToastSuccess"] = "Đã cập nhật hồ sơ cá nhân thành công.";
        }
        else
        {
            TempData["ToastError"] = res.ErrorMessage;
        }
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize]
    public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmNewPassword, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction(nameof(Login));

        if (newPassword != confirmNewPassword)
        {
            TempData["ToastError"] = "Mật khẩu mới và xác nhận không khớp.";
            return RedirectToAction(nameof(Profile));
        }

        var res = await authUseCase.ChangePasswordAsync(actor, currentPassword, newPassword, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đổi mật khẩu thành công." : res.ErrorMessage;
        return RedirectToAction(nameof(Profile));
    }

    [HttpGet("/Account/Family")]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> Family(CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var dependents = await familyUseCase.GetDependentsAsync(actor, ct);
        return View(new FamilyDependentsViewModel { Dependents = dependents });
    }

    [HttpPost("/Account/CreateDependent")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> CreateDependent(
        string name, DateOnly? dateOfBirth, string gender, string phone, string relationship, string notes, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await familyUseCase.CreateDependentAsync(actor,
            new SaveDependentCommand(name, dateOfBirth, gender, phone, relationship, notes), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? $"Đã thêm hồ sơ người thân {res.Value!.Name}."
            : res.ErrorMessage;
        return RedirectToAction(nameof(Family));
    }

    [HttpPost("/Account/UpdateDependent")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> UpdateDependent(
        int dependentId, string name, DateOnly? dateOfBirth, string gender, string phone, string relationship, string notes, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await familyUseCase.UpdateDependentAsync(actor, dependentId,
            new SaveDependentCommand(name, dateOfBirth, gender, phone, relationship, notes), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã cập nhật hồ sơ người thân."
            : res.ErrorMessage;
        return RedirectToAction(nameof(Family));
    }

    [HttpPost("/Account/DeleteDependent")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> DeleteDependent(int dependentId, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await familyUseCase.DeleteDependentAsync(actor, dependentId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã xóa hồ sơ người thân."
            : res.ErrorMessage;
        return RedirectToAction(nameof(Family));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    private Task SignInAsync(AuthenticatedUserDto user, bool rememberMe) =>
        HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            ClaimsPrincipalExtensions.BuildPrincipal(user),
            new AuthenticationProperties { IsPersistent = rememberMe, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) });

    private IActionResult RedirectAfterLogin(UserRole role, string? returnUrl)
    {
        var trimmed = returnUrl?.Trim();
        if (!string.IsNullOrEmpty(trimmed) && Url.IsLocalUrl(trimmed) && ShouldHonorReturnUrl(trimmed))
            return LocalRedirect(trimmed);

        return role switch
        {
            UserRole.Admin => RedirectToAction("Dashboard", "Admin"),
            UserRole.Receptionist => RedirectToAction("CheckIn", "Queue"),
            UserRole.Doctor => RedirectToAction("Schedule", "Doctor"),
            _ => RedirectToAction("Index", "Home")
        };
    }

    private static bool ShouldHonorReturnUrl(string trimmed)
    {
        var pathEnd = trimmed.IndexOfAny(['?', '#']);
        var rawPath = pathEnd >= 0 ? trimmed[..pathEnd] : trimmed;
        if (rawPath.StartsWith("~/", StringComparison.Ordinal))
            rawPath = rawPath[1..];
        var pathOnly = rawPath.TrimEnd('/');

        if (pathOnly.Length == 0 && !trimmed.Contains('?'))
            return false;

        return !pathOnly.Equals("/Account/Login", StringComparison.OrdinalIgnoreCase)
            && !pathOnly.Equals("/Account/Register", StringComparison.OrdinalIgnoreCase)
            && !pathOnly.Equals("/Account/Logout", StringComparison.OrdinalIgnoreCase)
            && !pathOnly.StartsWith("/Account/Login/", StringComparison.OrdinalIgnoreCase)
            && !pathOnly.StartsWith("/Account/Register/", StringComparison.OrdinalIgnoreCase)
            && !pathOnly.StartsWith("/Account/Logout/", StringComparison.OrdinalIgnoreCase);
    }
}
