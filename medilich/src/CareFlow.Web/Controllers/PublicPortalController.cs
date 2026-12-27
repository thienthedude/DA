using CareFlow.Application.UseCases;
using CareFlow.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class PublicPortalController(
    IScheduleUseCase scheduleUseCase,
    IBookingUseCase bookingUseCase) : Controller
{
    [HttpGet("/Doctors")]
    public async Task<IActionResult> Doctors(int? specialtyId = null, string? q = null, CancellationToken ct = default)
    {
        var specialties = await scheduleUseCase.GetSpecialtiesAsync(ct);
        var doctors = await scheduleUseCase.GetPublicDoctorDirectoryAsync(specialtyId, q, ct);

        return View(new PublicDoctorsViewModel
        {
            SelectedSpecialtyId = specialtyId,
            Query = q ?? "",
            Specialties = specialties,
            Doctors = doctors
        });
    }

    [HttpGet("/Lookup")]
    public async Task<IActionResult> Lookup(string? bookingCode = null, string? phoneLast4 = null, CancellationToken ct = default)
    {
        var model = new PublicLookupViewModel { BookingCode = bookingCode ?? "", PhoneLast4 = phoneLast4 ?? "" };
        if (!string.IsNullOrWhiteSpace(bookingCode) || !string.IsNullOrWhiteSpace(phoneLast4))
        {
            model.Searched = true;
            var res = await bookingUseCase.PublicLookupAsync(model.BookingCode, model.PhoneLast4, ct);
            if (res.Success) model.Result = res.Value;
            else model.ErrorMessage = res.ErrorMessage;
        }
        return View(model);
    }

    [HttpPost("/Lookup")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LookupPost(string bookingCode, string phoneLast4, CancellationToken ct = default)
    {
        var model = new PublicLookupViewModel { BookingCode = bookingCode ?? "", PhoneLast4 = phoneLast4 ?? "", Searched = true };
        var res = await bookingUseCase.PublicLookupAsync(model.BookingCode, model.PhoneLast4, ct);
        if (res.Success) model.Result = res.Value;
        else model.ErrorMessage = res.ErrorMessage;
        return View("Lookup", model);
    }
}
