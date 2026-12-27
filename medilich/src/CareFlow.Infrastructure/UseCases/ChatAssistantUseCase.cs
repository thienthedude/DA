using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Assistant;

namespace CareFlow.Infrastructure.UseCases;

public sealed class ChatAssistantUseCase(
    IScheduleUseCase scheduleUseCase,
    IGeminiTextClient geminiClient,
    ChatAssistantRateLimiter rateLimiter,
    TimeProvider clock) : IChatAssistantUseCase
{
    private const int MaxMessageLength = 500;
    private const int MaxSuggestedSlots = 3;

    private static readonly Regex DosageRegex = new(
        @"(?<![a-z0-9])\d+\s*(mg|ml|mcg|vien)(?![a-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly string[] DrugNameKeywords =
    [
        "paracetamol", "ibuprofen", "amoxicillin", "augmentin", "azithromycin",
        "cephalexin", "aspirin", "panadol", "efferalgan", "hapacol",
        "decolgen", "tiffy", "strepsils", "corticoid", "prednisolon",
        "omeprazol", "berberin", "smecta", "cetirizin", "loratadin"
    ];

    private static readonly string[] AffirmativeMedicalAdvicePhrases =
    [
        "ban nen uong",
        "hay uong thuoc",
        "co the uong thuoc",
        "ban nen dung thuoc",
        "ban co the dung thuoc",
        "uong thuoc",
        "su dung thuoc",
        "uong khang sinh",
        "dung khang sinh",
        "boi thuoc",
        "nho thuoc",
        "ban co the bi benh",
        "kha nang cao ban bi",
        "ban dang mac benh",
        "chan doan la",
        "phac do dieu tri"
    ];

    public async Task<AppResult<ChatAssistantReplyDto>> AskAsync(
        ActorContext? actor,
        ChatAssistantRequest request,
        string? clientKey = null,
        CancellationToken ct = default)
    {
        var message = request?.Message?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(message))
        {
            return AppResult<ChatAssistantReplyDto>.Fail(
                AppErrorCode.Validation,
                "Vui lòng nhập nội dung câu hỏi hoặc nhu cầu đặt lịch khám.");
        }

        if (message.Length > MaxMessageLength)
        {
            return AppResult<ChatAssistantReplyDto>.Fail(
                AppErrorCode.Validation,
                $"Nội dung câu hỏi tối đa {MaxMessageLength} ký tự. Vui lòng rút gọn để trợ lý hỗ trợ nhanh hơn.");
        }

        var effectiveKey = actor is not null
            ? $"u:{actor.UserId}"
            : $"ip:{(string.IsNullOrWhiteSpace(clientKey) ? "local" : clientKey.Trim())}";

        if (!rateLimiter.TryConsume(effectiveKey, out var retryAfter))
        {
            return AppResult<ChatAssistantReplyDto>.Fail(
                AppErrorCode.RateLimited,
                $"Bạn đang gửi câu hỏi hơi nhanh. Vui lòng thử lại sau khoảng {retryAfter} giây.");
        }

        var specialties = await scheduleUseCase.GetSpecialtiesAsync(ct);
        var doctors = await scheduleUseCase.GetActiveDoctorsAsync(null, ct);
        var vnNow = BookingPolicy.ToVietnamNow(clock.GetUtcNow());

        var extracted = AssistantQueryExtractor.Extract(message, vnNow, specialties, doctors);

        // Strict medical safety boundary: never diagnose illness or suggest medications/treatment.
        if (SchedulingAssistantPolicy.IsMedicalDiagnosisOrPrescriptionRequest(message))
        {
            IReadOnlyList<AssistantSuggestedSlotDto> medicalSlots = [];
            if (extracted.SpecialtyId.HasValue)
            {
                var (fetched, _) = await FetchTopSlotsAsync(
                    extracted.SpecialtyId.Value,
                    extracted.DoctorId,
                    extracted.Day,
                    extracted.PreferredTime,
                    extracted.Session,
                    specialties,
                    doctors,
                    ct);
                medicalSlots = fetched;
            }

            return AppResult<ChatAssistantReplyDto>.Ok(new ChatAssistantReplyDto(
                Reply: SchedulingAssistantPolicy.BuildMedicalRefusalReply(extracted.SpecialtyName),
                Mode: "offline",
                GuardrailTriggered: true,
                SuggestedSlots: medicalSlots,
                QuickSuggestions: BuildMedicalQuickSuggestions(extracted.SpecialtyName, specialties)));
        }

        IReadOnlyList<AssistantSuggestedSlotDto> suggestedSlots = [];
        bool usedFallbackDays = false;
        int? targetSpecialtyId = extracted.SpecialtyId;
        string? targetSpecialtyName = extracted.SpecialtyName;

        if (extracted.Intent == AssistantIntent.ScheduleSearch)
        {
            targetSpecialtyId ??= specialties.FirstOrDefault()?.Id;
            if (targetSpecialtyId.HasValue)
            {
                targetSpecialtyName ??= specialties.FirstOrDefault(s => s.Id == targetSpecialtyId.Value)?.Name;
                var (fetched, usedFallback) = await FetchTopSlotsAsync(
                    targetSpecialtyId.Value,
                    extracted.DoctorId,
                    extracted.Day,
                    extracted.PreferredTime,
                    extracted.Session,
                    specialties,
                    doctors,
                    ct);
                suggestedSlots = fetched;
                usedFallbackDays = usedFallback;
            }
        }

        var offlineReply = BuildOfflineReply(
            extracted,
            targetSpecialtyName,
            suggestedSlots,
            usedFallbackDays,
            specialties,
            doctors);

        var quickSuggestions = BuildQuickSuggestions(
            extracted,
            targetSpecialtyName,
            specialties);

        if (geminiClient.IsConfigured)
        {
            var systemInstruction = BuildSystemInstruction(
                vnNow,
                specialties,
                doctors,
                extracted,
                targetSpecialtyName,
                suggestedSlots,
                usedFallbackDays);

            var geminiResponse = await geminiClient.GenerateTextAsync(
                new GeminiGenerateRequest(systemInstruction, message, request?.History),
                ct);

            if (geminiResponse.Success && !string.IsNullOrWhiteSpace(geminiResponse.Text))
            {
                var replyText = geminiResponse.Text.Trim();
                if (ContainsUnsafeMedicalAdvice(replyText))
                {
                    return AppResult<ChatAssistantReplyDto>.Ok(new ChatAssistantReplyDto(
                        Reply: SchedulingAssistantPolicy.BuildMedicalRefusalReply(extracted.SpecialtyName),
                        Mode: "offline",
                        GuardrailTriggered: true,
                        SuggestedSlots: suggestedSlots,
                        QuickSuggestions: BuildMedicalQuickSuggestions(extracted.SpecialtyName, specialties)));
                }

                return AppResult<ChatAssistantReplyDto>.Ok(new ChatAssistantReplyDto(
                    Reply: replyText,
                    Mode: "gemini",
                    GuardrailTriggered: false,
                    SuggestedSlots: suggestedSlots,
                    QuickSuggestions: quickSuggestions));
            }
        }

        return AppResult<ChatAssistantReplyDto>.Ok(new ChatAssistantReplyDto(
            Reply: offlineReply,
            Mode: "offline",
            GuardrailTriggered: false,
            SuggestedSlots: suggestedSlots,
            QuickSuggestions: quickSuggestions));
    }

    private async Task<(IReadOnlyList<AssistantSuggestedSlotDto> Slots, bool UsedFallback)> FetchTopSlotsAsync(
        int specialtyId,
        int? doctorId,
        DateOnly day,
        TimeOnly preferredTime,
        DaySession session,
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors,
        CancellationToken ct)
    {
        var criteria = new SearchCriteria(
            specialtyId,
            doctorId,
            day,
            preferredTime,
            session,
            SchedulingMode.Balanced);

        var suggestion = await scheduleUseCase.SuggestSlotsAsync(
            criteria,
            fallbackDays: 7,
            maxFallbackSlots: MaxSuggestedSlots,
            ct);

        var usedFallback = suggestion.Slots.Count == 0 && suggestion.FallbackSlots.Count > 0;
        var sourceSlots = suggestion.Slots.Count > 0
            ? suggestion.Slots
            : suggestion.FallbackSlots;

        if (sourceSlots.Count == 0)
        {
            return ([], false);
        }

        var specialtyName = specialties.FirstOrDefault(s => s.Id == specialtyId)?.Name ?? "Chuyên khoa";
        var doctorLookup = doctors
            .GroupBy(d => d.Id)
            .ToDictionary(g => g.Key, g => g.First());

        var mapped = new List<AssistantSuggestedSlotDto>(Math.Min(MaxSuggestedSlots, sourceSlots.Count));
        foreach (var slot in sourceSlots.Take(MaxSuggestedSlots))
        {
            doctorLookup.TryGetValue(slot.DoctorId, out var doctor);

            var doctorTitle = !string.IsNullOrWhiteSpace(slot.DoctorTitle)
                ? slot.DoctorTitle
                : doctor?.Title ?? "Bác sĩ chuyên khoa";
            var clinicRoom = !string.IsNullOrWhiteSpace(slot.ClinicRoom)
                ? slot.ClinicRoom
                : doctor?.ClinicRoom ?? string.Empty;

            var slotDayIso = slot.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var slotHm = slot.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
            var sessionParam = slot.Start.Hour < 12 ? nameof(DaySession.Morning) : nameof(DaySession.Afternoon);
            var doctorQuery = slot.DoctorId > 0 ? $"&doctorId={slot.DoctorId}" : string.Empty;
            var quickPickUrl = $"/?specialtyId={specialtyId}{doctorQuery}&day={slotDayIso}&preferredTime={slotHm}&session={sessionParam}";

            mapped.Add(new AssistantSuggestedSlotDto(
                DoctorId: slot.DoctorId,
                ShiftId: slot.ShiftId,
                SpecialtyId: specialtyId,
                SpecialtyName: specialtyName,
                DoctorName: slot.DoctorName,
                DoctorTitle: doctorTitle,
                ClinicRoom: clinicRoom,
                Start: slot.Start,
                End: slot.End,
                MatchScore: slot.MatchScore,
                Reason: slot.Reason,
                QuickPickUrl: quickPickUrl));
        }

        return (mapped, usedFallback);
    }

    private static string BuildOfflineReply(
        ExtractedScheduleQuery extracted,
        string? targetSpecialtyName,
        IReadOnlyList<AssistantSuggestedSlotDto> suggestedSlots,
        bool usedFallbackDays,
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors)
    {
        return extracted.Intent switch
        {
            AssistantIntent.ScheduleSearch => BuildScheduleOfflineReply(
                extracted,
                targetSpecialtyName,
                suggestedSlots,
                usedFallbackDays,
                specialties),
            AssistantIntent.ClinicFaq => BuildFaqOfflineReply(extracted.FaqTopic, specialties, doctors),
            AssistantIntent.Greeting => BuildGreetingOfflineReply(specialties),
            _ => BuildGeneralOfflineReply(specialties)
        };
    }

    private static string BuildScheduleOfflineReply(
        ExtractedScheduleQuery extracted,
        string? targetSpecialtyName,
        IReadOnlyList<AssistantSuggestedSlotDto> suggestedSlots,
        bool usedFallbackDays,
        IReadOnlyList<Specialty> specialties)
    {
        var inv = CultureInfo.InvariantCulture;
        var specLabel = string.IsNullOrWhiteSpace(targetSpecialtyName) ? "chuyên khoa phù hợp" : targetSpecialtyName;
        var dayLabel = extracted.Day.ToString("dd/MM/yyyy", inv);
        var sessionLabel = FormatSessionLabel(extracted.Session);
        var doctorSuffix = string.IsNullOrWhiteSpace(extracted.DoctorName) ? string.Empty : $" cùng {extracted.DoctorName}";

        if (suggestedSlots.Count > 0)
        {
            var sb = new StringBuilder();
            if (usedFallbackDays)
            {
                sb.Append($"Hiện ngày {dayLabel}{(sessionLabel.Length > 0 ? $" ({sessionLabel})" : "")} đã hết khung giờ trống cho {specLabel}{doctorSuffix}. ");
                sb.Append($"Tôi đã tìm {suggestedSlots.Count} khung giờ trống gần nhất trong 7 ngày tới: ");
            }
            else
            {
                sb.Append($"Tôi tìm thấy {suggestedSlots.Count} khung giờ trống phù hợp cho {specLabel}{doctorSuffix} ngày {dayLabel}");
                if (sessionLabel.Length > 0)
                {
                    sb.Append($" ({sessionLabel})");
                }
                sb.Append(": ");
            }

            var summaries = suggestedSlots.Select(s =>
                $"{s.Start.ToString("HH:mm", inv)} ngày {s.Start.ToString("dd/MM", inv)} - {s.DoctorName} ({(string.IsNullOrWhiteSpace(s.ClinicRoom) ? s.SpecialtyName : s.ClinicRoom)})");
            sb.Append(string.Join("; ", summaries));
            sb.Append(". Bạn có thể bấm trực tiếp vào thẻ giờ khám bên dưới để điền sẵn thông tin và đặt lịch ngay.");

            if (!extracted.SpecialtyId.HasValue && specialties.Count > 1)
            {
                var otherSpecs = string.Join(", ", specialties.Select(s => s.Name));
                sb.Append($" Nếu bạn muốn đổi sang chuyên khoa khác ({otherSpecs}), hãy nhắn tên chuyên khoa nhé.");
            }

            return sb.ToString();
        }

        return $"Hiện tại chưa còn khung giờ trống phù hợp cho {specLabel}{doctorSuffix} trong 7 ngày tính từ {dayLabel}" +
               $"{(sessionLabel.Length > 0 ? $" ({sessionLabel})" : "")}. " +
               "Bạn có thể thử chọn buổi khám khác, bỏ lọc bác sĩ cụ thể hoặc vào trang đặt lịch chính (/) để đăng ký danh sách chờ khi có chỗ trống.";
    }

    private static string BuildFaqOfflineReply(
        string? faqTopic,
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors)
    {
        return faqTopic switch
        {
            "cancel_reschedule" =>
                "Bạn có thể tự đổi lịch hoặc hủy lịch hẹn trực tuyến trước giờ khám tối thiểu 2 tiếng trong mục Lịch hẹn của tôi sau khi đăng nhập. " +
                "Nếu còn dưới 2 tiếng trước giờ khám hoặc cần hỗ trợ khẩn, vui lòng liên hệ trực tiếp quầy lễ tân phòng khám CareFlow.",

            "lookup" =>
                "Bạn có thể tra cứu nhanh lịch hẹn tại trang Tra cứu lịch hẹn (/Lookup) bằng mã đặt lịch và 4 số cuối số điện thoại đăng ký, không cần đăng nhập. " +
                "Nếu đã đăng nhập tài khoản bệnh nhân, bạn cũng có thể xem đầy đủ lịch khám và mã QR phiếu hẹn trong mục Lịch hẹn của tôi.",

            "family" =>
                "CareFlow hỗ trợ lưu hồ sơ người thân để bạn đặt lịch khám hộ cho con nhỏ, bố mẹ hoặc thành viên gia đình. " +
                "Sau khi đăng nhập tài khoản bệnh nhân, hãy vào mục Hồ sơ người thân (/Account/Family) để thêm thông tin thành viên, rồi chọn tên người được khám ngay tại bước đặt lịch trên trang chủ.",

            "queue_board" =>
                "Bạn có thể theo dõi số thứ tự đang khám và danh sách chờ theo từng phòng khám tại Bảng gọi số (/QueueBoard). " +
                "Sau khi làm thủ tục tiếp đón tại quầy lễ tân, số thứ tự của bạn sẽ tự động hiển thị trên màn hình chờ và cập nhật liên tục.",

            "checkin" =>
                "Khi đến khám, bạn nên có mặt trước giờ hẹn khoảng 10–15 phút, mang theo giấy tờ tùy thân và mã đặt lịch (hoặc mã QR phiếu khám). " +
                "Bạn xuất trình mã tại quầy lễ tân để hoàn tất tiếp đón, nhận số thứ tự và theo dõi lượt vào phòng trên Bảng gọi số (/QueueBoard).",

            "hours" =>
                "Phòng khám CareFlow tiếp nhận đặt lịch và thăm khám ngoại trú theo hai khung ca chính mỗi ngày: buổi sáng 08:00 – 12:00 và buổi chiều 13:30 – 16:30 (tùy lịch trực từng bác sĩ). " +
                "Bạn có thể nhắn tên chuyên khoa hoặc bác sĩ cùng ngày dự kiến để tôi kiểm tra ngay các khung giờ còn trống.",

            "doctors" => BuildDoctorsOverviewReply(specialties, doctors),

            _ => BuildGeneralOfflineReply(specialties)
        };
    }

    private static string BuildDoctorsOverviewReply(
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors)
    {
        if (specialties.Count == 0)
        {
            return "Bạn có thể xem danh sách bác sĩ và lịch khám chi tiết tại trang Danh bạ bác sĩ (/Doctors) hoặc trang chủ đặt lịch (/).";
        }

        var doctorsBySpecialty = doctors.ToLookup(d => d.SpecialtyId);
        var parts = new List<string>(specialties.Count);

        foreach (var spec in specialties)
        {
            var specDoctors = doctorsBySpecialty[spec.Id].Select(d => d.Name).ToArray();
            if (specDoctors.Length > 0)
            {
                parts.Add($"{spec.Name} ({string.Join(", ", specDoctors)})");
            }
            else
            {
                parts.Add(spec.Name);
            }
        }

        return $"CareFlow hiện có {specialties.Count} chuyên khoa với {doctors.Count} bác sĩ đang tiếp nhận đặt lịch: {string.Join("; ", parts)}. " +
               "Bạn có thể xem hồ sơ chi tiết tại trang Bác sĩ (/Doctors) hoặc nhắn tên chuyên khoa/bác sĩ kèm ngày khám để tôi tìm giờ trống ngay.";
    }

    private static string BuildGreetingOfflineReply(IReadOnlyList<Specialty> specialties)
    {
        var specHint = specialties.Count > 0
            ? $" Các chuyên khoa hiện có: {string.Join(", ", specialties.Select(s => s.Name))}."
            : string.Empty;

        return "Xin chào! Tôi là Trợ lý đặt lịch CareFlow. Tôi có thể giúp bạn tìm khung giờ trống theo chuyên khoa/bác sĩ, giải đáp quy định đổi/hủy lịch, tra cứu mã hẹn (/Lookup), bảng gọi số (/QueueBoard) và đặt lịch cho người thân (/Account/Family)." +
               specHint +
               " Bạn muốn đặt lịch khám chuyên khoa nào và vào ngày nào?";
    }

    private static string BuildGeneralOfflineReply(IReadOnlyList<Specialty> specialties)
    {
        var specHint = specialties.Count > 0
            ? $" Các chuyên khoa đang mở lịch: {string.Join(", ", specialties.Select(s => s.Name))}."
            : string.Empty;

        return "Trợ lý đặt lịch CareFlow có thể giúp bạn kiểm tra khung giờ trống thực tế, chọn bác sĩ/chuyên khoa phù hợp và hướng dẫn các tiện ích như tra cứu lịch hẹn (/Lookup), bảng gọi số (/QueueBoard), hồ sơ người thân (/Account/Family) hay quy định đổi/hủy lịch trước 2 tiếng." +
               specHint +
               " Hãy nhắn tên chuyên khoa hoặc bác sĩ cùng ngày/buổi bạn muốn khám để tôi gợi ý khung giờ ngay nhé.";
    }

    private static string BuildSystemInstruction(
        DateTime vnNow,
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors,
        ExtractedScheduleQuery extracted,
        string? targetSpecialtyName,
        IReadOnlyList<AssistantSuggestedSlotDto> suggestedSlots,
        bool usedFallbackDays)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(1600);

        sb.AppendLine("Bạn là Trợ lý đặt lịch CareFlow, trợ lý hỗ trợ đặt lịch khám ngoại trú tại phòng khám CareFlow.");
        sb.AppendLine("NGUYÊN TẮC BẮT BUỘC:");
        sb.AppendLine("1. TUYỆT ĐỐI KHÔNG chẩn đoán bệnh, KHÔNG đoán nguyên nhân bệnh, KHÔNG kê đơn, KHÔNG gợi ý tên thuốc/liều dùng hay phác đồ điều trị.");
        sb.AppendLine("2. CHỈ sử dụng thông tin chuyên khoa, bác sĩ, quy định và danh sách khung giờ trống được cung cấp bên dưới. TUYỆT ĐỐI KHÔNG tự bịa bác sĩ, phòng khám, giờ trống hoặc đường dẫn.");
        sb.AppendLine("3. Trả lời bằng tiếng Việt tự nhiên, thân thiện, ngắn gọn (2 đến 4 câu), không dùng thuật ngữ kỹ thuật.");
        sb.AppendLine("4. Nếu có khung giờ trống trong dữ liệu, hãy nhắc người dùng có thể bấm trực tiếp vào thẻ giờ khám bên dưới để chọn và đặt lịch ngay.");
        sb.AppendLine();
        sb.AppendLine($"Thời gian hiện tại (giờ Việt Nam): {vnNow.ToString("dd/MM/yyyy HH:mm", inv)}");
        sb.AppendLine("Quy định phòng khám CareFlow:");
        sb.AppendLine("- Khung ca tham khảo: sáng 08:00-12:00, chiều 13:30-16:30 (tùy lịch trực từng bác sĩ).");
        sb.AppendLine("- Đổi hoặc hủy lịch: bệnh nhân tự thao tác trước giờ khám tối thiểu 2 tiếng; dưới 2 tiếng liên hệ quầy lễ tân.");
        sb.AppendLine("- Tra cứu mã hẹn không cần đăng nhập: /Lookup (nhập mã đặt lịch và 4 số cuối SĐT).");
        sb.AppendLine("- Bảng gọi số trực tiếp theo phòng: /QueueBoard.");
        sb.AppendLine("- Quản lý và đặt lịch hộ người thân: đăng nhập rồi vào /Account/Family.");
        sb.AppendLine("- Tiếp đón tại phòng khám: đến trước 10-15 phút, mang giấy tờ tùy thân và mã đặt lịch/QR đến quầy lễ tân.");
        sb.AppendLine("- Danh bạ bác sĩ: /Doctors.");
        sb.AppendLine();

        sb.AppendLine("Danh mục chuyên khoa & bác sĩ hiện đang hoạt động:");
        var doctorsBySpec = doctors.ToLookup(d => d.SpecialtyId);
        foreach (var spec in specialties)
        {
            var specDocs = doctorsBySpec[spec.Id]
                .Select(d => $"{d.Name} ({d.Title}, {d.ClinicRoom})")
                .ToArray();
            sb.Append("- ").Append(spec.Name);
            if (!string.IsNullOrWhiteSpace(spec.Code))
            {
                sb.Append(" [").Append(spec.Code).Append(']');
            }
            if (specDocs.Length > 0)
            {
                sb.Append(": ").Append(string.Join(", ", specDocs));
            }
            sb.AppendLine();
        }

        if (extracted.Intent == AssistantIntent.ScheduleSearch)
        {
            sb.AppendLine();
            sb.AppendLine($"Kết quả tra cứu giờ trống thực tế (Chuyên khoa: {targetSpecialtyName ?? "Chưa rõ"}, Ngày mong muốn: {extracted.Day.ToString("dd/MM/yyyy", inv)}, Buổi: {FormatSessionLabelOrAll(extracted.Session)}{(string.IsNullOrWhiteSpace(extracted.DoctorName) ? "" : $", Bác sĩ: {extracted.DoctorName}")}):");

            if (suggestedSlots.Count > 0)
            {
                if (usedFallbackDays)
                {
                    sb.AppendLine("Lưu ý: Ngày người dùng hỏi đã hết chỗ; các khung giờ dưới đây là khung giờ trống gần nhất trong 7 ngày tới.");
                }

                foreach (var slot in suggestedSlots)
                {
                    sb.Append("- ")
                      .Append(slot.Start.ToString("HH:mm", inv))
                      .Append('-')
                      .Append(slot.End.ToString("HH:mm", inv))
                      .Append(" ngày ")
                      .Append(slot.Start.ToString("dd/MM/yyyy", inv))
                      .Append(" | ")
                      .Append(slot.DoctorName)
                      .Append(" (")
                      .Append(slot.DoctorTitle)
                      .Append(", ")
                      .Append(slot.ClinicRoom)
                      .Append(") | Chuyên khoa: ")
                      .Append(slot.SpecialtyName)
                      .Append(" | Lý do gợi ý: ")
                      .AppendLine(slot.Reason);
                }
            }
            else
            {
                sb.AppendLine("Hiện không có khung giờ trống phù hợp trong 7 ngày tới cho bộ lọc này. Hãy khuyên người dùng thử ngày/buổi khác hoặc vào trang chủ (/) để đăng ký danh sách chờ.");
            }
        }

        return sb.ToString();
    }

    private static IReadOnlyList<string> BuildQuickSuggestions(
        ExtractedScheduleQuery extracted,
        string? targetSpecialtyName,
        IReadOnlyList<Specialty> specialties)
    {
        if (extracted.Intent == AssistantIntent.ScheduleSearch)
        {
            var specName = !string.IsNullOrWhiteSpace(targetSpecialtyName)
                ? targetSpecialtyName
                : specialties.FirstOrDefault()?.Name ?? "Nội tổng quát";

            var altSessionPrompt = extracted.Session == DaySession.Morning
                ? $"Tìm lịch {specName} buổi chiều"
                : $"Tìm lịch {specName} buổi sáng";

            return
            [
                altSessionPrompt,
                "Quy định đổi và hủy lịch hẹn",
                "Hướng dẫn thủ tục tiếp đón",
                "Cách đặt lịch khám cho người thân"
            ];
        }

        if (extracted.Intent == AssistantIntent.ClinicFaq)
        {
            return extracted.FaqTopic switch
            {
                "cancel_reschedule" =>
                [
                    "Cách tra cứu mã đặt lịch",
                    "Tìm lịch khám Nội tổng quát ngày mai",
                    "Giờ làm việc của phòng khám",
                    "Hướng dẫn thủ tục tiếp đón"
                ],
                "lookup" =>
                [
                    "Xem bảng gọi số phòng khám ở đâu?",
                    "Quy định đổi và hủy lịch hẹn",
                    "Hướng dẫn thủ tục tiếp đón",
                    "Tìm lịch khám sáng mai"
                ],
                "family" =>
                [
                    "Tìm lịch khám Nhi khoa sáng mai",
                    "Tìm lịch khám Nội tổng quát ngày mai",
                    "Hướng dẫn thủ tục tiếp đón",
                    "Quy định đổi và hủy lịch hẹn"
                ],
                "queue_board" =>
                [
                    "Hướng dẫn thủ tục tiếp đón",
                    "Cách tra cứu mã đặt lịch",
                    "Giờ làm việc của phòng khám",
                    "Tìm lịch khám ngày mai"
                ],
                "checkin" =>
                [
                    "Xem bảng gọi số phòng khám ở đâu?",
                    "Cách tra cứu mã đặt lịch",
                    "Giờ làm việc của phòng khám",
                    "Quy định đổi và hủy lịch hẹn"
                ],
                "hours" =>
                [
                    "Tìm lịch khám Nội tổng quát sáng mai",
                    "Phòng khám có những chuyên khoa nào?",
                    "Hướng dẫn thủ tục tiếp đón",
                    "Cách tra cứu mã đặt lịch"
                ],
                "doctors" =>
                [
                    "Tìm lịch khám Nội tổng quát sáng mai",
                    "Tìm lịch khám Nhi khoa ngày mai",
                    "Tìm lịch khám Da liễu buổi chiều",
                    "Giờ làm việc của phòng khám"
                ],
                _ => DefaultQuickSuggestions()
            };
        }

        return DefaultQuickSuggestions();
    }

    private static IReadOnlyList<string> BuildMedicalQuickSuggestions(
        string? suggestedSpecialtyName,
        IReadOnlyList<Specialty> specialties)
    {
        if (!string.IsNullOrWhiteSpace(suggestedSpecialtyName))
        {
            return
            [
                $"Tìm lịch khám {suggestedSpecialtyName} sáng mai",
                $"Tìm lịch khám {suggestedSpecialtyName} buổi chiều",
                "Phòng khám có những bác sĩ nào?",
                "Hướng dẫn thủ tục tiếp đón"
            ];
        }

        var firstSpec = specialties.FirstOrDefault()?.Name ?? "Nội tổng quát";
        return
        [
            $"Tìm lịch khám {firstSpec} sáng mai",
            "Phòng khám có những chuyên khoa nào?",
            "Giờ làm việc của phòng khám",
            "Cách tra cứu mã đặt lịch"
        ];
    }

    private static IReadOnlyList<string> DefaultQuickSuggestions() =>
    [
        "Tìm lịch khám Nội tổng quát sáng mai",
        "Tìm lịch khám Nhi khoa ngày mai",
        "Quy định đổi và hủy lịch hẹn",
        "Cách tra cứu mã đặt lịch"
    ];

    private static bool ContainsUnsafeMedicalAdvice(string text)
    {
        var normalized = SchedulingAssistantPolicy.NormalizeVietnamese(text);
        if (string.IsNullOrEmpty(normalized)) return false;

        if (DosageRegex.IsMatch(normalized))
        {
            return true;
        }

        var searchable = ToSearchableWords(normalized);
        foreach (var drug in DrugNameKeywords)
        {
            if (searchable.Contains($" {drug} ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        var sentences = normalized.Split(['.', '!', '?', ';', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var sentence in sentences)
        {
            var searchableSentence = ToSearchableWords(sentence);
            if (searchableSentence.Contains(" khong ", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var phrase in AffirmativeMedicalAdvicePhrases)
            {
                if (searchableSentence.Contains($" {phrase} ", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string ToSearchableWords(string normalizedText)
    {
        var sb = new StringBuilder(normalizedText.Length + 2);
        sb.Append(' ');
        var previousWasSpace = true;

        foreach (var ch in normalizedText)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                previousWasSpace = false;
            }
            else if (!previousWasSpace)
            {
                sb.Append(' ');
                previousWasSpace = true;
            }
        }

        if (!previousWasSpace)
        {
            sb.Append(' ');
        }

        return sb.ToString();
    }

    private static string FormatSessionLabel(DaySession session) => session switch
    {
        DaySession.Morning => "buổi sáng",
        DaySession.Afternoon => "buổi chiều",
        _ => string.Empty
    };

    private static string FormatSessionLabelOrAll(DaySession session) => session switch
    {
        DaySession.Morning => "Buổi sáng",
        DaySession.Afternoon => "Buổi chiều",
        _ => "Cả ngày"
    };
}
