using System.Globalization;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class QueueController(
    IQueueUseCase queueUseCase,
    IScheduleUseCase scheduleUseCase,
    IClinicAdminUseCase clinicAdminUseCase,
    TimeProvider clock) : Controller
{
    [HttpGet("/Staff/CheckIn")]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CheckIn(string? code = null, CancellationToken ct = default)
    {
        var model = await BuildDeskModelAsync(code ?? "", null, null, ct);
        return View(model);
    }

    [HttpPost("/Staff/CheckIn")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CheckInSubmit(string codeOrQr, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.CheckInByCodeAsync(actor, codeOrQr ?? "", ct);

        if (res.Success && res.Value is not null)
        {
            TempData["ToastSuccess"] = res.Value.AlreadyCheckedIn
                ? $"Phiếu {res.Value.Visit.BookingCode} đã tiếp đón trước đó · Số thứ tự #{res.Value.QueueNumber:00}."
                : $"Đã tiếp đón phiếu {res.Value.Visit.BookingCode} · Số thứ tự #{res.Value.QueueNumber:00} ({res.Value.Visit.ClinicRoom}).";
        }
        else
        {
            TempData["ToastError"] = res.ErrorMessage ?? "Không thể tiếp đón phiếu hẹn này.";
        }

        var model = await BuildDeskModelAsync(
            res.Success ? "" : (codeOrQr ?? ""),
            res.Success ? res.Value : null,
            res.Success ? null : res.ErrorMessage,
            ct);
        return View("CheckIn", model);
    }

    [HttpPost("/Staff/WalkInCheckIn")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "FrontDeskOrAdmin")]
    public async Task<IActionResult> WalkInCheckIn(
        int? existingPatientId,
        string? newPatientName,
        string? newPatientPhone,
        string? newPatientGender,
        int specialtyId,
        int? doctorId,
        string? reason,
        CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.WalkInFastCheckInAsync(actor, new WalkInCheckInCommand(
            existingPatientId,
            newPatientName,
            newPatientPhone,
            newPatientGender,
            specialtyId,
            doctorId,
            reason), ct);

        if (res.Success && res.Value is not null)
        {
            TempData["ToastSuccess"] = $"Đã tiếp nhận khách vãng lai · Mã {res.Value.Visit.BookingCode} · STT #{res.Value.QueueNumber:00} (Phòng {res.Value.Visit.ClinicRoom}).";
        }
        else
        {
            TempData["ToastError"] = res.ErrorMessage ?? "Không thể tiếp nhận khách vãng lai.";
        }

        var model = await BuildDeskModelAsync(
            "",
            res.Success ? res.Value : null,
            res.Success ? null : res.ErrorMessage,
            ct);
        return View("CheckIn", model);
    }

    [HttpPost("/Staff/MarkNoShow")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> MarkNoShow(int visitId, string? note = null, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.MarkNoShowAsync(actor, visitId, note, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã ghi nhận bệnh nhân vắng mặt."
            : (res.ErrorMessage ?? "Không thể ghi nhận bệnh nhân vắng mặt.");
        return RedirectToAction(nameof(CheckIn));
    }

    [HttpGet("/QueueBoard")]
    public async Task<IActionResult> Board(string? day = null, CancellationToken ct = default)
    {
        var utc = clock.GetUtcNow();
        var now = BookingPolicy.ToVietnamNow(utc);
        var targetDay = DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(now);

        var rooms = await queueUseCase.GetLiveQueueBoardAsync(targetDay, ct);
        return View(new QueueBoardViewModel
        {
            Day = targetDay,
            NowVietnam = now,
            ServerUtcMs = utc.ToUnixTimeMilliseconds(),
            Rooms = rooms
        });
    }

    private async Task<CheckInDeskViewModel> BuildDeskModelAsync(
        string codeInput,
        CheckInTicketResultDto? lastResult,
        string? errorMessage,
        CancellationToken ct)
    {
        var now = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(now);
        var boards = await queueUseCase.GetLiveQueueBoardAsync(today, ct);
        var pendingToday = await queueUseCase.GetTodayPendingCheckInsAsync(today, ct);
        var specialties = await scheduleUseCase.GetSpecialtiesAsync(ct);
        var doctors = await scheduleUseCase.GetActiveDoctorsAsync(null, ct);
        var patientsForWalkIn = User.IsFrontDesk()
            ? await clinicAdminUseCase.GetPatientsAsync(null, 200, ct)
            : [];

        return new CheckInDeskViewModel
        {
            CodeInput = codeInput,
            Today = today,
            NowVietnam = now,
            LastResult = lastResult,
            ErrorMessage = errorMessage,
            RoomBoards = boards,
            PendingCheckIns = pendingToday,
            Specialties = specialties,
            Doctors = doctors,
            PatientsForWalkIn = patientsForWalkIn
        };
    }
}
