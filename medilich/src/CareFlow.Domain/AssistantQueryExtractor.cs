using System.Globalization;
using System.Text.RegularExpressions;

namespace CareFlow.Domain;

public enum AssistantIntent
{
    ScheduleSearch,
    ClinicFaq,
    Greeting,
    General
}

public sealed record ExtractedScheduleQuery(
    AssistantIntent Intent,
    int? SpecialtyId,
    string? SpecialtyName,
    int? DoctorId,
    string? DoctorName,
    DateOnly Day,
    bool HasExplicitDay,
    DaySession Session,
    TimeOnly PreferredTime,
    bool HasExplicitTime,
    string? FaqTopic);

public static class AssistantQueryExtractor
{
    private static readonly Regex ExplicitDateRegex = new(
        @"(?<!\d)(\d{1,2})[/-](\d{1,2})(?:[/-](\d{2,4}))?(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex PreferredTimeRegex = new(
        @"(?<![a-z0-9])(\d{1,2})\s*(?:(h)(?![a-z])|(:)|(gio)(?![a-z]))\s*(\d{2}(?!\d))?(?:\s*(ruoi)(?![a-z]))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly HashSet<string> DoctorTitleTokens = new(StringComparer.Ordinal)
    {
        "bs", "bac", "si", "pgs", "ts", "ths", "cki", "ckii", "gs"
    };

    private static readonly string[] NhiDirectPhrases =
    [
        "nhi khoa", "khoa nhi", "kham nhi", "bac si nhi", "bs nhi", "chuyen khoa nhi", "phong nhi",
        "tre em", "em be", "con nho", "be nha", "tre nho", "so sinh",
        "con trai", "con gai", "cho be", "be bi"
    ];

    private static readonly string[] NhiParticlePredecessors =
    [
        "khong", "duoc", "nha", "vay", "the", "sao", "ha", "a", "nhu", "dau", "nao"
    ];

    private static readonly string[] DalHints =
    [
        "da lieu", "man ngua", "noi me day", "me day", "di ung da", "mun trung ca",
        "viem da", "nam da", "ngua da", "cham da", "soi da", "kham da",
        "noi man", "bi mun", "noi mun", "da mat", "di ung"
    ];

    private static readonly string[] TmhHints =
    [
        "tai mui hong", "dau hong", "viem hong", "u tai", "dau tai", "nghet mui",
        "viem xoang", "xoang", "so mui", "ho keo dai", "amidan", "noi soi hong",
        "viem mui", "chay mui", "khan tieng", "rat hong", "thinh luc",
        "kham hong", "kham tai", "kham mui"
    ];

    private static readonly string[] MatDefiniteHints =
    [
        "nhan khoa", "kham mat", "khoa mat", "bac si mat", "bs mat",
        "dau mat", "do mat", "mo mat", "can thi", "thi luc", "khuc xa",
        "moi mat", "kho mat", "nho mat", "ngua mat", "sung mat", "chay nuoc mat", "kiem tra mat"
    ];

    private static readonly string[] NonEyeMatCollocations =
    [
        "mat khau", "vang mat", "co mat", "chong mat", "mat ngu", "mat suc",
        "mat nuoc", "mat phi", "mat tien", "mat thoi gian", "mat can bang", "mat tri",
        "da mat", "rua mat", "khuon mat", "truoc mat", "mat mun", "mat na",
        "bi mat", "than mat", "mat troi", "mat me", "cho mat", "lan mat"
    ];

    private static readonly string[] NtqHints =
    [
        "noi tong quat", "tong quat", "noi khoa", "kham noi", "suc khoe dinh ky",
        "kham dinh ky", "kham suc khoe", "huyet ap", "tim mach", "dau dau",
        "met moi", "da day", "dau bung", "sot", "chong mat", "mat ngu",
        "tieu duong", "mo mau"
    ];

    private static readonly string[] NonTomorrowMaiCollocations =
    [
        "thoai mai", "khuyen mai", "mai toc", "hoang mai", "xuan mai",
        "ngoc mai", "thanh mai", "thu mai", "phuong mai", "hoa mai", "mai sau"
    ];

    private static readonly string[] NonMorningSangCollocations =
    [
        "sang loc", "sang trong", "doi sang", "chuyen sang", "lui sang", "hoan sang",
        "doi lich sang", "chuyen lich sang", "sang chieu", "sang tuan"
    ];

    private static readonly string[] SlotAvailabilityKeywords =
    [
        "gio trong", "lich trong", "con cho", "ranh", "khung gio", "slot", "tim lich", "con lich"
    ];

    private static readonly string[] GeneralScheduleKeywords =
    [
        "gio trong", "lich trong", "dat lich", "lich kham", "ranh", "con cho",
        "kham", "bac si", "dat hen", "lich hen", "chuyen khoa", "khung gio", "con lich"
    ];

    private static readonly string[] GreetingPhrases =
    [
        "xin chao", "chao", "chao ban", "chao tro ly", "chao shop", "chao phong kham",
        "hello", "hi", "hey", "alo", "good morning", "good afternoon"
    ];

    public static ExtractedScheduleQuery Extract(
        string message,
        DateTime nowVietnam,
        IReadOnlyList<Specialty> specialties,
        IReadOnlyList<Doctor> doctors)
    {
        message ??= string.Empty;
        specialties ??= [];
        doctors ??= [];

        var rawLower = message.Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
        var normalized = SchedulingAssistantPolicy.NormalizeVietnamese(message);
        var searchable = SchedulingAssistantPolicy.ToSearchableWords(normalized);
        var today = DateOnly.FromDateTime(nowVietnam);

        // 1. Detect Doctor first (and infer specialty from doctor)
        int? doctorId = null;
        string? doctorName = null;
        int? specialtyId = null;
        string? specialtyName = null;

        var matchedDoctor = MatchDoctor(searchable, doctors);
        if (matchedDoctor is not null)
        {
            doctorId = matchedDoctor.Id;
            doctorName = matchedDoctor.Name;
            specialtyId = matchedDoctor.SpecialtyId;
            specialtyName = specialties.FirstOrDefault(s => s.Id == matchedDoctor.SpecialtyId)?.Name;
        }
        else
        {
            // 2. Detect Specialty by name/code or natural care hints
            var matchedSpecialty = MatchSpecialty(rawLower, searchable, specialties);
            if (matchedSpecialty is not null)
            {
                specialtyId = matchedSpecialty.Id;
                specialtyName = matchedSpecialty.Name;
            }
        }

        // 3. Detect FAQ topic (used alongside schedule cues to determine final intent)
        var detectedFaqTopic = DetectFaqTopic(searchable);

        // 4. Detect Date
        var (day, hasExplicitDay) = ExtractDate(rawLower, normalized, searchable, today, nowVietnam.Hour);

        // 5. Detect Session
        var session = ExtractSession(rawLower, searchable);

        // 6. Detect PreferredTime
        var isCancelPolicyQuery = detectedFaqTopic == "cancel_reschedule";
        var (preferredTime, hasExplicitTime) = ExtractPreferredTime(normalized, session, isCancelPolicyQuery);

        // 7. Determine Intent
        var hasSlotAvailability = SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, SlotAvailabilityKeywords);
        var hasGeneralSchedule = HasGeneralScheduleKeyword(searchable);
        var hasConcreteScheduleFilter =
            specialtyId.HasValue
            || doctorId.HasValue
            || hasExplicitDay
            || hasExplicitTime
            || session != DaySession.All
            || hasSlotAvailability;

        AssistantIntent intent;
        string? finalFaqTopic = null;

        if (detectedFaqTopic is not null)
        {
            bool overrideFaqWithSchedule = detectedFaqTopic switch
            {
                "family" or "doctors" => hasConcreteScheduleFilter,
                _ => hasSlotAvailability
                     || ((specialtyId.HasValue || doctorId.HasValue)
                         && (hasExplicitDay || hasExplicitTime || session != DaySession.All))
            };

            if (overrideFaqWithSchedule)
            {
                intent = AssistantIntent.ScheduleSearch;
            }
            else
            {
                intent = AssistantIntent.ClinicFaq;
                finalFaqTopic = detectedFaqTopic;
            }
        }
        else if (hasConcreteScheduleFilter || hasGeneralSchedule)
        {
            intent = AssistantIntent.ScheduleSearch;
        }
        else if (IsShortGreeting(searchable))
        {
            intent = AssistantIntent.Greeting;
        }
        else
        {
            intent = AssistantIntent.General;
        }

        return new ExtractedScheduleQuery(
            Intent: intent,
            SpecialtyId: specialtyId,
            SpecialtyName: specialtyName,
            DoctorId: doctorId,
            DoctorName: doctorName,
            Day: day,
            HasExplicitDay: hasExplicitDay,
            Session: session,
            PreferredTime: preferredTime,
            HasExplicitTime: hasExplicitTime,
            FaqTopic: finalFaqTopic);
    }

    private static Doctor? MatchDoctor(string searchable, IReadOnlyList<Doctor> doctors)
    {
        Doctor? bestDoctor = null;
        int bestRank = 0;
        int bestLength = 0;

        foreach (var doctor in doctors)
        {
            if (string.IsNullOrWhiteSpace(doctor.Name)) continue;

            var normalizedName = SchedulingAssistantPolicy.NormalizeVietnamese(doctor.Name);
            var searchableName = SchedulingAssistantPolicy.ToSearchableWords(normalizedName).Trim();
            if (string.IsNullOrEmpty(searchableName)) continue;

            var tokens = searchableName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cleanTokens = tokens.SkipWhile(t => DoctorTitleTokens.Contains(t)).ToArray();
            if (cleanTokens.Length == 0) cleanTokens = tokens;

            var fullClean = string.Join(' ', cleanTokens);

            if (SchedulingAssistantPolicy.ContainsPhrase(searchable, searchableName))
            {
                ConsiderCandidate(doctor, rank: 3, searchableName.Length);
                continue;
            }

            if (SchedulingAssistantPolicy.ContainsPhrase(searchable, fullClean))
            {
                ConsiderCandidate(doctor, rank: 2, fullClean.Length);
                continue;
            }

            if (cleanTokens.Length >= 2)
            {
                var lastTwo = $"{cleanTokens[^2]} {cleanTokens[^1]}";
                if (SchedulingAssistantPolicy.ContainsPhrase(searchable, lastTwo))
                {
                    ConsiderCandidate(doctor, rank: 1, lastTwo.Length);
                }
            }
        }

        return bestDoctor;

        void ConsiderCandidate(Doctor doc, int rank, int length)
        {
            if (rank > bestRank || (rank == bestRank && length > bestLength))
            {
                bestDoctor = doc;
                bestRank = rank;
                bestLength = length;
            }
        }
    }

    private static Specialty? MatchSpecialty(
        string rawLower,
        string searchable,
        IReadOnlyList<Specialty> specialties)
    {
        if (specialties.Count == 0) return null;

        // Pass 1: Direct specialty name or code match (longest name first)
        foreach (var specialty in specialties.OrderByDescending(s => s.Name.Length))
        {
            var normalizedFullName = SchedulingAssistantPolicy.NormalizeVietnamese(specialty.Name);
            var searchableFullName = SchedulingAssistantPolicy.ToSearchableWords(normalizedFullName).Trim();

            if (!string.IsNullOrEmpty(searchableFullName)
                && SchedulingAssistantPolicy.ContainsPhrase(searchable, searchableFullName))
            {
                return specialty;
            }

            // Also match primary name before parentheses (e.g., "Nhãn khoa (Mắt)" -> "nhan khoa")
            var parenIndex = specialty.Name.IndexOf('(');
            if (parenIndex > 0)
            {
                var baseName = SchedulingAssistantPolicy.ToSearchableWords(
                    SchedulingAssistantPolicy.NormalizeVietnamese(specialty.Name[..parenIndex])).Trim();
                if (!string.IsNullOrEmpty(baseName)
                    && SchedulingAssistantPolicy.ContainsPhrase(searchable, baseName))
                {
                    return specialty;
                }
            }

            // Explicit specialty code match (route NHI and MAT through smart guards)
            var normalizedCode = SchedulingAssistantPolicy.ToSearchableWords(
                SchedulingAssistantPolicy.NormalizeVietnamese(specialty.Code)).Trim();
            if (normalizedCode.Length >= 2)
            {
                if (normalizedCode == "nhi")
                {
                    if (MatchesSmartNhi(rawLower, searchable)) return specialty;
                }
                else if (normalizedCode == "mat")
                {
                    if (MatchesSmartEyeMat(rawLower, searchable)) return specialty;
                }
                else if (SchedulingAssistantPolicy.ContainsPhrase(searchable, normalizedCode))
                {
                    return specialty;
                }
            }
        }

        // Pass 2: Explicit organ-exam phrases before general pediatric/internal hints
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "kham mat", "khoa mat", "bac si mat", "bs mat", "nhan khoa"))
        {
            var mat = FindSpecialtyByCodeOrName(specialties, "MAT", "nhan khoa", "mat");
            if (mat is not null) return mat;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "kham da", "da lieu", "soi da"))
        {
            var dal = FindSpecialtyByCodeOrName(specialties, "DAL", "da lieu");
            if (dal is not null) return dal;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "tai mui hong", "noi soi hong", "kham hong", "kham tai", "kham mui"))
        {
            var tmh = FindSpecialtyByCodeOrName(specialties, "TMH", "tai mui hong");
            if (tmh is not null) return tmh;
        }

        // Pass 3: Natural Vietnamese care hints (NHI before NTQ so child fever maps to Nhi khoa)
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, NhiDirectPhrases)
            || MatchesChildConToi(rawLower, searchable)
            || MatchesSmartNhi(rawLower, searchable))
        {
            var nhi = FindSpecialtyByCodeOrName(specialties, "NHI", "nhi");
            if (nhi is not null) return nhi;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, DalHints))
        {
            var dal = FindSpecialtyByCodeOrName(specialties, "DAL", "da lieu");
            if (dal is not null) return dal;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, TmhHints))
        {
            var tmh = FindSpecialtyByCodeOrName(specialties, "TMH", "tai mui hong");
            if (tmh is not null) return tmh;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, MatDefiniteHints)
            || MatchesSmartEyeMat(rawLower, searchable))
        {
            var mat = FindSpecialtyByCodeOrName(specialties, "MAT", "nhan khoa", "mat");
            if (mat is not null) return mat;
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, NtqHints))
        {
            var ntq = FindSpecialtyByCodeOrName(specialties, "NTQ", "noi tong quat", "tong quat", "noi khoa");
            if (ntq is not null) return ntq;
        }

        return null;
    }

    private static Specialty? FindSpecialtyByCodeOrName(
        IReadOnlyList<Specialty> specialties,
        string code,
        params string[] nameHints)
    {
        foreach (var s in specialties)
        {
            if (!string.IsNullOrWhiteSpace(s.Code)
                && string.Equals(s.Code.Trim(), code, StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }
        }

        foreach (var s in specialties)
        {
            var searchableName = SchedulingAssistantPolicy.ToSearchableWords(
                SchedulingAssistantPolicy.NormalizeVietnamese(s.Name));
            if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchableName, nameHints))
            {
                return s;
            }
        }

        return null;
    }

    private static bool MatchesChildConToi(string rawLower, string searchable)
    {
        if (!SchedulingAssistantPolicy.ContainsPhrase(searchable, "con toi"))
            return false;

        // Avoid matching "còn tôi" (as for me)
        return !rawLower.Contains("còn tôi", StringComparison.Ordinal);
    }

    private static bool MatchesSmartNhi(string rawLower, string searchable)
    {
        if (!SchedulingAssistantPolicy.ContainsPhrase(searchable, "nhi"))
            return false;

        // If raw text only uses accented conversational particles like "nhỉ", ignore
        var rawTokens = ExtractRawWordTokens(rawLower);
        if (!rawTokens.Contains("nhi", StringComparer.Ordinal))
            return false;

        // Guard against unaccented conversational particle at end ("khong nhi", "duoc nhi")
        var words = searchable.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] != "nhi") continue;

            if (i == 0 || !NhiParticlePredecessors.Contains(words[i - 1], StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSmartEyeMat(string rawLower, string searchable)
    {
        if (!SchedulingAssistantPolicy.ContainsPhrase(searchable, "mat"))
            return false;

        var rawTokens = ExtractRawWordTokens(rawLower);
        if (rawTokens.Contains("mắt", StringComparer.Ordinal))
            return true;

        // If raw text uses non-eye Vietnamese words ("mật", "mất", "mặt", "mát") without "mắt" or unaccented "mat"
        bool hasNonEyeAccented = rawTokens.Any(t =>
            t is "mật" or "mất" or "mặt" or "mát");
        bool hasUnaccentedMat = rawTokens.Contains("mat", StringComparer.Ordinal);

        if (hasNonEyeAccented && !hasUnaccentedMat)
            return false;

        // For unaccented "mat", strip known non-eye collocations and verify "mat" still remains
        var filtered = searchable;
        foreach (var collocation in NonEyeMatCollocations)
        {
            filtered = filtered.Replace($" {collocation} ", " ", StringComparison.Ordinal);
        }

        return SchedulingAssistantPolicy.ContainsPhrase(filtered, "mat");
    }

    private static (DateOnly Day, bool HasExplicitDay) ExtractDate(
        string rawLower,
        string normalized,
        string searchable,
        DateOnly today,
        int currentHour)
    {
        // 1. Explicit dd/MM or dd-MM (with optional year)
        if (TryParseExplicitDate(normalized, today, out var parsedDate))
        {
            return (parsedDate, true);
        }

        // 2. Relative day keywords
        if (SchedulingAssistantPolicy.ContainsPhrase(searchable, "hom nay"))
        {
            return (today, true);
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "ngay mai", "sang mai", "chieu mai", "trua mai", "toi mai")
            || MatchesStandaloneTomorrowMai(searchable))
        {
            return (today.AddDays(1), true);
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "ngay kia", "ngay mot", "sang mot", "chieu mot", "trua mot", "toi mot")
            || ExtractRawWordTokens(rawLower).Contains("mốt", StringComparer.Ordinal))
        {
            return (today.AddDays(2), true);
        }

        // 3. Day of week ("thu 2".."thu 7", "chu nhat", "t2".."t7", "cn")
        if (TryParseDayOfWeek(rawLower, searchable, out var targetDow))
        {
            var diff = ((int)targetDow - (int)today.DayOfWeek + 7) % 7;
            if (diff == 0 && SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "tuan sau", "tuan toi"))
            {
                diff = 7;
            }

            return (today.AddDays(diff), true);
        }

        // 4. Default when no explicit day is given
        var defaultDay = currentHour < 16 ? today : today.AddDays(1);
        return (defaultDay, false);
    }

    private static bool MatchesStandaloneTomorrowMai(string searchable)
    {
        if (!SchedulingAssistantPolicy.ContainsPhrase(searchable, "mai"))
            return false;

        var filtered = searchable;
        foreach (var collocation in NonTomorrowMaiCollocations)
        {
            filtered = filtered.Replace($" {collocation} ", " ", StringComparison.Ordinal);
        }

        return SchedulingAssistantPolicy.ContainsPhrase(filtered, "mai");
    }

    private static bool TryParseExplicitDate(string normalized, DateOnly today, out DateOnly result)
    {
        result = default;
        var matches = ExplicitDateRegex.Matches(normalized);

        foreach (Match match in matches)
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var day)
                || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var month))
            {
                continue;
            }

            if (month is < 1 or > 12 || day is < 1 or > 31)
            {
                continue;
            }

            if (match.Groups[3].Success
                && int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear))
            {
                var year = parsedYear < 100 ? 2000 + parsedYear : parsedYear;
                if (year is >= 2000 and <= 2100 && day <= DateTime.DaysInMonth(year, month))
                {
                    result = new DateOnly(year, month, day);
                    return true;
                }
                continue;
            }

            // No explicit year: find nearest upcoming valid occurrence
            for (int offset = 0; offset <= 4; offset++)
            {
                var candidateYear = today.Year + offset;
                if (day > DateTime.DaysInMonth(candidateYear, month))
                {
                    continue;
                }

                var candidate = new DateOnly(candidateYear, month, day);
                if (candidate >= today)
                {
                    result = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseDayOfWeek(string rawLower, string searchable, out DayOfWeek dayOfWeek)
    {
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 2", "thu hai", "t2"))
        {
            dayOfWeek = DayOfWeek.Monday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 3", "thu ba", "t3"))
        {
            dayOfWeek = DayOfWeek.Tuesday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 4", "t4")
            || (SchedulingAssistantPolicy.ContainsPhrase(searchable, "thu tu")
                && !SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "so thu tu", "theo thu tu")
                && !rawLower.Contains("thứ tự", StringComparison.Ordinal)))
        {
            dayOfWeek = DayOfWeek.Wednesday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 5", "thu nam", "t5"))
        {
            dayOfWeek = DayOfWeek.Thursday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 6", "thu sau", "t6"))
        {
            dayOfWeek = DayOfWeek.Friday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "thu 7", "thu bay", "t7"))
        {
            dayOfWeek = DayOfWeek.Saturday;
            return true;
        }
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "chu nhat", "cn"))
        {
            dayOfWeek = DayOfWeek.Sunday;
            return true;
        }

        dayOfWeek = default;
        return false;
    }

    private static DaySession ExtractSession(string rawLower, string searchable)
    {
        bool hasMorning =
            SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "buoi sang", "sang nay", "sang mai", "sang mot", "dau gio sang")
            || (SchedulingAssistantPolicy.ContainsPhrase(searchable, "dau gio")
                && !SchedulingAssistantPolicy.ContainsPhrase(searchable, "dau gio chieu"))
            || MatchesStandaloneMorningSang(rawLower, searchable);

        bool hasAfternoon =
            SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "buoi chieu", "chieu nay", "chieu mai", "chieu mot", "dau gio chieu", "buoi trua", "trua nay", "trua mai", "trua")
            || (SchedulingAssistantPolicy.ContainsPhrase(searchable, "chieu")
                && !SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, "chieu cao", "chieu dai", "doi chieu"));

        if (hasMorning && !hasAfternoon) return DaySession.Morning;
        if (hasAfternoon && !hasMorning) return DaySession.Afternoon;
        return DaySession.All;
    }

    private static bool MatchesStandaloneMorningSang(string rawLower, string searchable)
    {
        if (!SchedulingAssistantPolicy.ContainsPhrase(searchable, "sang"))
            return false;

        var rawTokens = ExtractRawWordTokens(rawLower);
        if (rawTokens.Contains("sáng", StringComparer.Ordinal))
            return true;

        // If the message uses Vietnamese diacritics elsewhere, an unaccented "sang" is the preposition ("đổi sang..."), not "sáng"
        bool hasVietnameseDiacritics = rawLower.Any(ch => ch > 127);
        if (hasVietnameseDiacritics)
            return false;

        var filtered = searchable;
        foreach (var collocation in NonMorningSangCollocations)
        {
            filtered = filtered.Replace($" {collocation} ", " ", StringComparison.Ordinal);
        }

        return SchedulingAssistantPolicy.ContainsPhrase(filtered, "sang");
    }

    private static (TimeOnly PreferredTime, bool HasExplicitTime) ExtractPreferredTime(
        string normalized,
        DaySession session,
        bool isCancelPolicyQuery)
    {
        var matches = PreferredTimeRegex.Matches(normalized);
        foreach (Match match in matches)
        {
            var isColon = match.Groups[3].Success;
            if (isColon && !match.Groups[5].Success)
            {
                continue;
            }

            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour))
            {
                continue;
            }

            int minute = 0;
            if (match.Groups[5].Success)
            {
                if (!int.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minute))
                {
                    continue;
                }
            }
            else if (match.Groups[6].Success)
            {
                minute = 30;
            }

            if (hour is < 0 or > 23 || minute is < 0 or > 59)
            {
                continue;
            }

            // Avoid treating policy cutoff durations like "hủy trước 2 giờ" as an appointment clock time
            if (isCancelPolicyQuery && !isColon && minute == 0 && hour is >= 1 and <= 6)
            {
                var prefixStart = Math.Max(0, match.Index - 10);
                var prefix = normalized[prefixStart..match.Index];
                if (prefix.Contains("truoc", StringComparison.Ordinal))
                {
                    continue;
                }
            }

            if (session == DaySession.Afternoon && hour is >= 1 and <= 5)
            {
                hour += 12;
            }

            return (new TimeOnly(hour, minute), true);
        }

        var defaultTime = session == DaySession.Afternoon
            ? new TimeOnly(14, 0)
            : new TimeOnly(9, 0);

        return (defaultTime, false);
    }

    private static string? DetectFaqTopic(string searchable)
    {
        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "huy lich", "doi lich", "hoan lich", "chuyen lich", "thay doi lich",
                "quy dinh huy", "quy dinh doi", "chinh sach huy", "chinh sach doi",
                "huy hen", "doi hen", "huy kham", "doi gio kham", "cancel", "reschedule"))
        {
            return "cancel_reschedule";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "tra cuu", "ma dat lich", "ma lich hen", "ma lich kham", "tim lich hen",
                "kiem tra lich", "xem lai lich", "quen ma", "lookup", "booking code"))
        {
            return "lookup";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "bang hang doi", "hang doi", "so thu tu", "so stt", "dang goi so",
                "goi so", "luot kham", "man hinh cho", "cho bao lau", "queue"))
        {
            return "queue_board";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "check in", "checkin", "tiep don", "lam thu tuc", "quay le tan",
                "le tan", "quet qr", "ma qr", "den som", "mang theo gi", "thu tuc kham",
                "phieu kham", "giay to"))
        {
            return "checkin";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "gio lam viec", "gio mo cua", "mo cua", "dong cua", "lam viec may gio",
                "may gio mo", "may gio dong", "lam viec cuoi tuan", "co lam chu nhat",
                "thu 7 chu nhat co lam", "dia chi", "o dau", "lien he", "hotline",
                "so dien thoai", "working hours", "opening hours"))
        {
            return "hours";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "nguoi than", "gia dinh", "dat ho", "dat giup", "dat cho con",
                "dat cho bo", "dat cho me", "dat cho nguoi nha", "ho so gia dinh",
                "thanh vien", "family"))
        {
            return "family";
        }

        if (SchedulingAssistantPolicy.ContainsAnyPhrase(
                searchable,
                "danh sach bac si", "doi ngu bac si", "co nhung bac si nao", "bac si nao gioi",
                "co nhung chuyen khoa nao", "phong kham co khoa nao", "gioi thieu bac si",
                "thong tin bac si", "cac chuyen khoa", "cac khoa", "co nhung khoa nao"))
        {
            return "doctors";
        }

        return null;
    }

    private static bool HasGeneralScheduleKeyword(string searchable)
    {
        var withoutClinicNoun = searchable.Replace(" phong kham ", " ", StringComparison.Ordinal);
        return SchedulingAssistantPolicy.ContainsAnyPhrase(withoutClinicNoun, GeneralScheduleKeywords);
    }

    private static bool IsShortGreeting(string searchable)
    {
        var wordCount = searchable.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (wordCount == 0 || wordCount > 6) return false;

        return SchedulingAssistantPolicy.ContainsAnyPhrase(searchable, GreetingPhrases);
    }

    private static List<string> ExtractRawWordTokens(string rawLower)
    {
        var tokens = new List<string>();
        int start = -1;

        for (int i = 0; i < rawLower.Length; i++)
        {
            if (char.IsLetterOrDigit(rawLower[i]))
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                tokens.Add(rawLower[start..i]);
                start = -1;
            }
        }

        if (start >= 0)
        {
            tokens.Add(rawLower[start..]);
        }

        return tokens;
    }
}
