using System.Globalization;
using System.Text;

namespace CareFlow.Domain;

public static class SchedulingAssistantPolicy
{
    private static readonly string[] MedicalBoundaryPhrases =
    [
        // Diagnosis intent
        "chan doan",
        "chuan doan",
        "toi bi benh gi",
        "bi benh gi",
        "mac benh gi",
        "la benh gi",
        "doan benh",
        "benh gi vay",
        "trieu chung cua benh gi",
        "dau hieu cua benh gi",
        "co nguy hiem khong",
        "nguy hiem khong",
        "co phai ung thu",
        "co bi ung thu",
        "co bi tieu duong",
        "co bi sot xuat huyet",
        "co bi viem phoi",
        "co bi covid",
        "co phai bi benh",

        // Prescription, medication & dosage intent
        "ke don",
        "ke toa",
        "don thuoc",
        "toa thuoc",
        "uong thuoc gi",
        "uong thuoc nao",
        "dung thuoc gi",
        "dung thuoc nao",
        "mua thuoc gi",
        "boi thuoc gi",
        "nho thuoc gi",
        "co nen uong thuoc",
        "nen uong thuoc",
        "tu van thuoc",
        "goi y thuoc",
        "uong khang sinh",
        "dung khang sinh",
        "khang sinh gi",
        "thuoc tri",
        "thuoc chua",
        "thuoc dac tri",
        "lieu luong",
        "lieu dung",
        "uong may vien",

        // Treatment & cure intent
        "dieu tri",
        "phac do",
        "chua benh",
        "chua tri",
        "cach chua",
        "cach tri",
        "chua khoi",
        "tri khoi",

        // English equivalents
        "diagnose",
        "diagnosis",
        "prescribe",
        "prescription",
        "what medicine",
        "which medicine",
        "what medication",
        "what disease",
        "what illness",
        "dosage",
        "treatment plan",
        "how to cure",
        "how to treat"
    ];

    public static string NormalizeVietnamese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var lowered = text.ToLowerInvariant().Replace('đ', 'd');
        var decomposed = lowered.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var previousWasSpace = true;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            previousWasSpace = false;
        }

        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    public static bool IsMedicalDiagnosisOrPrescriptionRequest(string? message)
    {
        var normalized = NormalizeVietnamese(message);
        if (string.IsNullOrEmpty(normalized)) return false;

        var searchable = ToSearchableWords(normalized);
        foreach (var phrase in MedicalBoundaryPhrases)
        {
            if (ContainsPhrase(searchable, phrase))
            {
                return true;
            }
        }

        return false;
    }

    public static string BuildMedicalRefusalReply(string? suggestedSpecialtyName)
    {
        if (!string.IsNullOrWhiteSpace(suggestedSpecialtyName))
        {
            var specialty = suggestedSpecialtyName.Trim();
            return $"Xin lỗi, Trợ lý đặt lịch CareFlow chỉ hỗ trợ tra cứu giờ trống, chọn chuyên khoa/bác sĩ và hướng dẫn thủ tục tại phòng khám — không thể chẩn đoán bệnh, kê đơn thuốc hay tư vấn điều trị. " +
                   $"Để được thăm khám và tư vấn chính xác, bạn nên đặt lịch trực tiếp tại chuyên khoa {specialty} để gặp bác sĩ. " +
                   $"Bạn có thể chọn ngay một khung giờ trống bên dưới hoặc cho tôi biết ngày và buổi khám bạn mong muốn.";
        }

        return "Xin lỗi, Trợ lý đặt lịch CareFlow chỉ hỗ trợ tra cứu giờ trống, chọn chuyên khoa/bác sĩ và hướng dẫn thủ tục tại phòng khám — không thể chẩn đoán bệnh, kê đơn thuốc hay tư vấn điều trị. " +
               "Để được đánh giá chính xác và an toàn, bạn nên đặt lịch trực tiếp với bác sĩ tại CareFlow. " +
               "Nếu bạn muốn đặt lịch, hãy cho tôi biết chuyên khoa (hoặc nhu cầu khám), ngày và buổi khám bạn mong muốn nhé.";
    }

    internal static string ToSearchableWords(string normalizedText)
    {
        if (string.IsNullOrEmpty(normalizedText)) return " ";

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

    internal static bool ContainsPhrase(string searchableWords, string phrase)
    {
        if (string.IsNullOrEmpty(phrase)) return false;
        return searchableWords.Contains($" {phrase} ", StringComparison.Ordinal);
    }

    internal static bool ContainsAnyPhrase(string searchableWords, params string[] phrases)
    {
        foreach (var phrase in phrases)
        {
            if (ContainsPhrase(searchableWords, phrase))
            {
                return true;
            }
        }

        return false;
    }
}
