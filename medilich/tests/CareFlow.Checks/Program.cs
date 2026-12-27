using CareFlow.Domain;

internal static class Program
{
    private static readonly DateOnly Day = new(2026, 12, 10);
    private static readonly Doctor[] Doctors =
        [new(11, 1, "Bác sĩ An"), new(12, 1, "Bác sĩ Mai"), new(21, 2, "Bác sĩ Bình")];

    private static int Main()
    {
        (string Name, Action Run)[] cases =
        [
            ("BR-01 · Lọc chuyên khoa và ngày khám", FilterBySpecialtyAndDay),
            ("BR-01 · Chọn bác sĩ thuộc chuyên khoa", FilterByDoctor),
            ("BR-01 · Lưới bắt đầu đúng đầu ca, đủ thời lượng", ShiftGrid),
            ("BR-02 · Pending và Confirmed chặn lịch, Cancelled giải phóng", VisitStatuses),
            ("BR-02 · Hai lịch tiếp giáp, đúng bác sĩ", AdjacentAndOtherDoctor),
            ("BR-03 · Bỏ khung đã qua và giữ khung vừa bắt đầu", CurrentTime),
            ("BR-03 · Ngày đã qua, ngày không có ca và ngày hết chỗ", NoSlots),
            ("BR-03 · Khử trùng theo bác sĩ, giờ bắt đầu và giờ kết thúc", DuplicateSlots),
            ("BR-04 · Độ lệch, phân hạng khi hòa, tên bác sĩ và lời giải thích", Ranking),
            ("BR-04 · Dữ liệu đầu vào đổi thứ tự cho cùng kết quả", StableResults),
            ("Quy tắc khám · Gọi bệnh nhân vào phòng khám", CanCallIntoRoomRules),
            ("Quy tắc khám · Hoàn tất ca khám và chỉnh sửa kết quả", CanCompleteAndEditClinicalSummaryRules),
            ("Quy tắc khám · Ghi nhận vắng mặt và điều kiện đánh giá", CanMarkNoShowAndFeedbackRules),
            ("Quy tắc khám · Chặn hủy và đổi lịch với trạng thái đang khám, hoàn tất, vắng mặt", CancelAndRescheduleTerminalStatusRules),
            ("Trợ lý đặt lịch · Ranh giới y khoa từ chối chẩn đoán và kê đơn", AssistantMedicalBoundaryPolicyRules),
            ("Trợ lý đặt lịch · Trích xuất chuyên khoa, bác sĩ, ngày giờ, FAQ và tránh nhầm từ đồng âm", AssistantQueryExtractionRules)
        ];
        int failures = 0;
        foreach (var test in cases)
        {
            try
            {
                test.Run();
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.Name}\n  {error.Message}");
            }
        }
        Console.WriteLine($"{cases.Length - failures}/{cases.Length} ca kiểm thử đạt.");
        return failures == 0 ? 0 : 1;
    }

    private static DateTime At(int hour, int minute = 0) => Day.ToDateTime(new TimeOnly(hour, minute));
    private static SearchCriteria Search(int? doctor = null, int hour = 8) => new(1, doctor, Day, new TimeOnly(hour, 0));
    private static IReadOnlyList<Slot> Suggest(SearchCriteria criteria, Shift[] shifts, Visit[]? visits = null, DateTime? now = null) =>
        SlotRanker.Suggest(criteria, Doctors, shifts, visits ?? [], now ?? At(0).AddDays(-2));

    private static void FilterBySpecialtyAndDay()
    {
        Shift[] shifts = [new(21, At(8), At(8, 30), 30), new(11, At(8).AddDays(-1), At(8, 30).AddDays(-1), 30),
            new(12, At(8).AddDays(1), At(8, 30).AddDays(1), 30), new(12, At(8), At(8, 30), 30), new(11, At(8), At(8, 30), 30)];
        ExpectSlots(Suggest(Search(), shifts), (11, At(8), At(8, 30)), (12, At(8), At(8, 30)));
        ExpectSlots(Suggest(Search() with { SpecialtyId = 2 }, shifts), (21, At(8), At(8, 30)));
        ExpectSlots(Suggest(Search() with { Day = Day.AddDays(1) }, shifts), (12, At(8).AddDays(1), At(8, 30).AddDays(1)));
    }

    private static void FilterByDoctor()
    {
        Shift[] shifts = [new(11, At(8), At(8, 30), 30), new(12, At(8), At(8, 30), 30), new(21, At(8), At(8, 30), 30)];
        ExpectSlots(Suggest(Search(12), shifts), (12, At(8), At(8, 30)));
        ExpectSlots(Suggest(Search(21), shifts));
    }

    private static void ShiftGrid()
    {
        Shift[] shifts = [new(11, At(8, 7), At(9, 10), 20), new(12, At(10), At(10, 15), 20), new(12, At(11, 5), At(11, 25), 20)];
        ExpectSlots(Suggest(Search(), shifts), (11, At(8, 7), At(8, 27)), (11, At(8, 27), At(8, 47)),
            (11, At(8, 47), At(9, 7)), (12, At(11, 5), At(11, 25)));
    }

    private static void VisitStatuses()
    {
        Shift[] shifts = [new(11, At(8), At(10), 30)];
        Visit[] visits = [new(11, At(8, 25), At(8, 45), VisitStatus.Pending),
            new(11, At(9, 5), At(9, 10), VisitStatus.Confirmed), new(11, At(9, 30), At(10), VisitStatus.Cancelled)];
        ExpectSlots(Suggest(Search(), shifts, visits), (11, At(9, 30), At(10)));
    }

    private static void AdjacentAndOtherDoctor()
    {
        Shift[] shifts = [new(11, At(9), At(9, 30), 30), new(12, At(9), At(9, 30), 30)];
        Visit[] visits = [new(11, At(8, 30), At(9), VisitStatus.Pending),
            new(11, At(9, 30), At(10), VisitStatus.Confirmed), new(12, At(8, 55), At(9, 35), VisitStatus.Confirmed)];
        ExpectSlots(Suggest(Search(), shifts, visits), (11, At(9), At(9, 30)));
    }

    private static void CurrentTime()
    {
        Shift[] shifts = [new(11, At(8), At(9, 30), 30)];
        ExpectSlots(Suggest(Search(), shifts, now: At(8, 30)), (11, At(8, 30), At(9)), (11, At(9), At(9, 30)));
        ExpectSlots(Suggest(Search(), shifts, now: At(8, 30).AddSeconds(1)), (11, At(9), At(9, 30)));
    }

    private static void NoSlots()
    {
        Shift[] shifts = [new(11, At(8), At(9), 30)];
        ExpectSlots(Suggest(Search(), shifts, now: At(0).AddDays(1)));
        ExpectSlots(Suggest(Search(), []));
        ExpectSlots(Suggest(Search(), shifts, [new(11, At(8), At(9), VisitStatus.Confirmed)]));
    }

    private static void DuplicateSlots()
    {
        Shift[] shifts = [new(11, At(8), At(9), 30), new(11, At(8), At(8, 30), 30),
            new(11, At(8), At(8, 15), 15), new(12, At(8), At(8, 30), 30)];
        ExpectSlots(Suggest(Search(), shifts), (11, At(8), At(8, 15)), (11, At(8), At(8, 30)),
            (12, At(8), At(8, 30)), (11, At(8, 30), At(9)));
    }

    private static Shift[] RankingShifts() =>
    [
        new(11, At(8, 30), At(9), 30), new(12, At(8, 50), At(9, 5), 15),
        new(11, At(8, 50), At(9, 20), 30), new(11, At(9, 10), At(9, 40), 30),
        new(11, At(8, 50), At(9, 5), 15), new(12, At(9), At(9, 15), 15)
    ];

    private static void Ranking()
    {
        var slots = Suggest(Search(hour: 9), RankingShifts());
        ExpectSlots(slots, (12, At(9), At(9, 15)), (11, At(8, 50), At(9, 5)),
            (11, At(8, 50), At(9, 20)), (12, At(8, 50), At(9, 5)),
            (11, At(9, 10), At(9, 40)), (11, At(8, 30), At(9)));
        int[] distances = [0, 10, 10, 10, 10, 30];
        for (int i = 0; i < slots.Count; i++)
        {
            Slot slot = slots[i];
            Require(slot.DistanceMinutes == distances[i], $"Độ lệch ở vị trí {i + 1}: {slot.DistanceMinutes}");
            Require(slot.DoctorName == Doctors.Single(d => d.Id == slot.DoctorId).Name, $"Sai tên bác sĩ cho khung {slot.Start:t}");
            Require(!string.IsNullOrWhiteSpace(slot.Reason) && slot.Reason.Any(char.IsLetter), $"Thiếu lời giải thích cho khung {slot.Start:t}");
        }

        var closest = Suggest(Search() with { PreferredTime = new TimeOnly(8, 57) },
            [new(11, At(8, 50), At(9, 5), 15), new(12, At(9), At(9, 15), 15)]);
        ExpectSlots(closest, (12, At(9), At(9, 15)), (11, At(8, 50), At(9, 5)));
        Require(closest[0].DistanceMinutes == 3 && closest[1].DistanceMinutes == 7, "Độ lệch sai khi 08:57.");

        var almost = At(8, 59).AddSeconds(1);
        var exactFirst = Suggest(Search(hour: 9), [new(11, almost, almost.AddMinutes(15), 15), new(12, At(9), At(9, 15), 15)]);
        ExpectSlots(exactFirst, (12, At(9), At(9, 15)), (11, almost, almost.AddMinutes(15)));
    }

    private static void StableResults()
    {
        var criteria = Search(hour: 9);
        var shifts = RankingShifts();
        Visit[] visits = [new(11, At(8, 30), At(9), VisitStatus.Cancelled), new(12, At(9, 10), At(9, 20), VisitStatus.Confirmed)];
        var first = Suggest(criteria, shifts, visits).ToArray();
        var reversed = SlotRanker.Suggest(criteria, Doctors.Reverse().ToArray(), shifts.Reverse().ToArray(), visits.Reverse().ToArray(), At(0).AddDays(-2));
        Require(first.Length > 1 && first.SequenceEqual(reversed), "Đổi thứ tự đầu vào làm thay đổi kết quả.");
        Require(first.SequenceEqual(Suggest(criteria, shifts, visits)), "Hai lần tìm cho kết quả khác nhau.");
    }

    private static void CanCallIntoRoomRules()
    {
        Require(BookingPolicy.CanCallIntoRoom(UserRole.Doctor, VisitStatus.Confirmed, isCheckedIn: true, roomAlreadyHasInProgress: false).Allowed,
            "Bác sĩ phải được gọi bệnh nhân đã tiếp đón vào phòng trống.");
        Require(BookingPolicy.CanCallIntoRoom(UserRole.Admin, VisitStatus.Pending, isCheckedIn: true, roomAlreadyHasInProgress: false).Allowed,
            "Quản trị viên phải được gọi bệnh nhân đã tiếp đón vào phòng trống.");

        Require(!BookingPolicy.CanCallIntoRoom(UserRole.Patient, VisitStatus.Confirmed, true, false).Allowed,
            "Bệnh nhân không được gọi bệnh nhân vào phòng.");
        Require(!BookingPolicy.CanCallIntoRoom(UserRole.Receptionist, VisitStatus.Confirmed, true, false).Allowed,
            "Lễ tân không được gọi bệnh nhân vào phòng khám.");
        Require(!BookingPolicy.CanCallIntoRoom(UserRole.Doctor, VisitStatus.Confirmed, isCheckedIn: false, roomAlreadyHasInProgress: false).Allowed,
            "Không được gọi vào phòng khi bệnh nhân chưa tiếp đón.");
        Require(!BookingPolicy.CanCallIntoRoom(UserRole.Doctor, VisitStatus.Confirmed, isCheckedIn: true, roomAlreadyHasInProgress: true).Allowed,
            "Không được gọi thêm bệnh nhân khi phòng đang có ca khám diễn ra.");

        foreach (var blockedStatus in new[] { VisitStatus.InProgress, VisitStatus.Completed, VisitStatus.Cancelled, VisitStatus.NoShow })
        {
            Require(!BookingPolicy.CanCallIntoRoom(UserRole.Doctor, blockedStatus, true, false).Allowed,
                $"Không được gọi vào phòng khi lịch ở trạng thái {blockedStatus}.");
        }
    }

    private static void CanCompleteAndEditClinicalSummaryRules()
    {
        Require(BookingPolicy.CanCompleteVisit(UserRole.Doctor, VisitStatus.InProgress, isCheckedIn: true).Allowed,
            "Bác sĩ phải được hoàn tất ca đang khám.");
        Require(BookingPolicy.CanCompleteVisit(UserRole.Admin, VisitStatus.InProgress, isCheckedIn: false).Allowed,
            "Quản trị viên phải được hoàn tất ca đang khám.");
        Require(BookingPolicy.CanCompleteVisit(UserRole.Doctor, VisitStatus.Confirmed, isCheckedIn: true).Allowed,
            "Bác sĩ phải được hoàn tất ca đã tiếp đón.");
        Require(BookingPolicy.CanCompleteVisit(UserRole.Doctor, VisitStatus.Pending, isCheckedIn: true).Allowed,
            "Bác sĩ phải được hoàn tất ca chờ đã tiếp đón.");

        Require(!BookingPolicy.CanCompleteVisit(UserRole.Doctor, VisitStatus.Confirmed, isCheckedIn: false).Allowed,
            "Không được hoàn tất lịch chưa tiếp đón và chưa vào phòng.");
        Require(!BookingPolicy.CanCompleteVisit(UserRole.Patient, VisitStatus.InProgress, true).Allowed,
            "Bệnh nhân không được hoàn tất ca khám.");
        Require(!BookingPolicy.CanCompleteVisit(UserRole.Receptionist, VisitStatus.InProgress, true).Allowed,
            "Lễ tân không được hoàn tất ca khám.");

        foreach (var blockedStatus in new[] { VisitStatus.Completed, VisitStatus.Cancelled, VisitStatus.NoShow })
        {
            Require(!BookingPolicy.CanCompleteVisit(UserRole.Doctor, blockedStatus, true).Allowed,
                $"Không được hoàn tất ca ở trạng thái {blockedStatus}.");
        }

        Require(BookingPolicy.CanEditClinicalSummary(UserRole.Doctor, VisitStatus.Completed).Allowed,
            "Bác sĩ phải được chỉnh sửa kết quả ca đã hoàn tất.");
        Require(BookingPolicy.CanEditClinicalSummary(UserRole.Admin, VisitStatus.Completed).Allowed,
            "Quản trị viên phải được chỉnh sửa kết quả ca đã hoàn tất.");
        Require(!BookingPolicy.CanEditClinicalSummary(UserRole.Patient, VisitStatus.Completed).Allowed,
            "Bệnh nhân không được chỉnh sửa kết quả khám.");
        Require(!BookingPolicy.CanEditClinicalSummary(UserRole.Receptionist, VisitStatus.Completed).Allowed,
            "Lễ tân không được chỉnh sửa kết quả khám.");

        foreach (var nonCompleted in new[] { VisitStatus.Pending, VisitStatus.Confirmed, VisitStatus.InProgress, VisitStatus.Cancelled, VisitStatus.NoShow })
        {
            Require(!BookingPolicy.CanEditClinicalSummary(UserRole.Doctor, nonCompleted).Allowed,
                $"Không được chỉnh sửa kết quả khi trạng thái là {nonCompleted}.");
        }
    }

    private static void CanMarkNoShowAndFeedbackRules()
    {
        foreach (var staffRole in new[] { UserRole.Doctor, UserRole.Admin, UserRole.Receptionist })
        {
            foreach (var activeStatus in new[] { VisitStatus.Pending, VisitStatus.Confirmed, VisitStatus.InProgress })
            {
                Require(BookingPolicy.CanMarkNoShow(staffRole, activeStatus).Allowed,
                    $"{staffRole} phải được ghi nhận vắng mặt cho trạng thái {activeStatus}.");
            }
            foreach (var closedStatus in new[] { VisitStatus.NoShow, VisitStatus.Completed, VisitStatus.Cancelled })
            {
                Require(!BookingPolicy.CanMarkNoShow(staffRole, closedStatus).Allowed,
                    $"Không được ghi nhận vắng mặt khi lịch ở trạng thái {closedStatus}.");
            }
        }
        Require(!BookingPolicy.CanMarkNoShow(UserRole.Patient, VisitStatus.Confirmed).Allowed,
            "Bệnh nhân không được tự ghi nhận vắng mặt.");

        Require(BookingPolicy.CanSubmitFeedback(VisitStatus.Completed, isCheckedIn: false).Allowed,
            "Bệnh nhân phải được gửi đánh giá sau khi ca khám hoàn tất.");
        Require(BookingPolicy.CanSubmitFeedback(VisitStatus.Confirmed, isCheckedIn: true).Allowed,
            "Bệnh nhân đã tiếp đón phải được gửi đánh giá.");
        Require(BookingPolicy.CanSubmitFeedback(VisitStatus.InProgress, isCheckedIn: true).Allowed,
            "Bệnh nhân đang khám đã tiếp đón phải được gửi đánh giá.");
        Require(!BookingPolicy.CanSubmitFeedback(VisitStatus.Confirmed, isCheckedIn: false).Allowed,
            "Chưa tiếp đón và chưa hoàn tất không được gửi đánh giá.");
        Require(!BookingPolicy.CanSubmitFeedback(VisitStatus.Cancelled, isCheckedIn: true).Allowed,
            "Lịch đã hủy không được gửi đánh giá.");
        Require(!BookingPolicy.CanSubmitFeedback(VisitStatus.NoShow, isCheckedIn: true).Allowed,
            "Lịch vắng mặt không được gửi đánh giá.");
    }

    private static void CancelAndRescheduleTerminalStatusRules()
    {
        var visitStart = At(10, 0);
        var wellBefore = At(7, 0);

        foreach (var status in new[] { VisitStatus.InProgress, VisitStatus.Completed, VisitStatus.NoShow })
        {
            Require(!BookingPolicy.CanPatientCancelOrReschedule(status, visitStart, wellBefore).Allowed,
                $"Bệnh nhân không được hủy/đổi lịch khi trạng thái là {status}.");

            foreach (var role in new[] { UserRole.Patient, UserRole.Doctor, UserRole.Admin, UserRole.Receptionist })
            {
                Require(!BookingPolicy.CanCancel(role, status, visitStart, wellBefore).Allowed,
                    $"{role} không được hủy lịch khi trạng thái là {status}.");
                Require(!BookingPolicy.CanReschedule(role, status, visitStart, wellBefore).Allowed,
                    $"{role} không được đổi lịch khi trạng thái là {status}.");
            }
        }

        // SlotRanker: InProgress giữ chỗ, còn Completed và NoShow giải phóng khung giờ
        Shift[] shifts = [new(11, At(8), At(9, 30), 30)];
        Visit[] visits =
        [
            new(11, At(8), At(8, 30), VisitStatus.InProgress),
            new(11, At(8, 30), At(9), VisitStatus.Completed),
            new(11, At(9), At(9, 30), VisitStatus.NoShow)
        ];
        ExpectSlots(Suggest(Search(), shifts, visits), (11, At(8, 30), At(9)), (11, At(9), At(9, 30)));
    }

    private static void AssistantMedicalBoundaryPolicyRules()
    {
        string[] blockedQueries =
        [
            "Tôi bị bệnh gì và uống thuốc gì?",
            "chan doan giup toi",
            "ke don thuoc dau hong",
            "Bị ho sốt nên dùng kháng sinh gì, liều lượng mấy viên?",
            "Phác đồ điều trị viêm xoang như thế nào?"
        ];

        foreach (var query in blockedQueries)
        {
            Require(SchedulingAssistantPolicy.IsMedicalDiagnosisOrPrescriptionRequest(query),
                $"Phải chặn câu hỏi chẩn đoán/kê đơn: \"{query}\".");
        }

        string[] allowedQueries =
        [
            "Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?",
            "Con tôi 5 tuổi khám khoa nào?",
            "Quy định hủy lịch trước mấy tiếng?",
            "Cho mình xem lịch khám BS. Nguyễn Minh An buổi chiều",
            "Tra cứu mã lịch hẹn ở đâu?"
        ];

        foreach (var query in allowedQueries)
        {
            Require(!SchedulingAssistantPolicy.IsMedicalDiagnosisOrPrescriptionRequest(query),
                $"Không được chặn nhầm câu hỏi đặt lịch/thủ tục: \"{query}\".");
        }

        var refusalWithSpec = SchedulingAssistantPolicy.BuildMedicalRefusalReply("Tai Mũi Họng");
        Require(refusalWithSpec.Contains("Tai Mũi Họng", StringComparison.Ordinal)
                && refusalWithSpec.Contains("không thể chẩn đoán", StringComparison.OrdinalIgnoreCase),
            "Phản hồi từ chối y khoa kèm chuyên khoa thiếu nội dung hướng dẫn đặt lịch.");

        var refusalGeneral = SchedulingAssistantPolicy.BuildMedicalRefusalReply(null);
        Require(refusalGeneral.Contains("không thể chẩn đoán", StringComparison.OrdinalIgnoreCase),
            "Phản hồi từ chối y khoa tổng quát thiếu lời từ chối rõ ràng.");
    }

    private static void AssistantQueryExtractionRules()
    {
        Specialty[] specialties =
        [
            new(1, "Nội tổng quát", "NTQ"),
            new(2, "Nhi khoa", "NHI"),
            new(3, "Da liễu", "DAL"),
            new(4, "Nhãn khoa (Mắt)", "MAT"),
            new(5, "Tai Mũi Họng", "TMH")
        ];

        Doctor[] clinicDoctors =
        [
            new(1, 1, "BS. Nguyễn Minh An", "PGS.TS. BS Nội khoa", 16, "P.101"),
            new(2, 2, "BS. Phạm Ngọc Linh", "BS CKII Nhi khoa", 14, "P.201"),
            new(3, 3, "BS. Đỗ Thu Hà", "BS CKI Da liễu", 10, "P.301"),
            new(4, 4, "BS. Hoàng Gia Bảo", "BS CKII Nhãn khoa", 15, "P.401"),
            new(5, 5, "BS. Lê Việt Khang", "BS CKII Tai Mũi Họng", 13, "P.501")
        ];

        var nowVn = new DateTime(2026, 12, 10, 9, 0, 0);
        var today = new DateOnly(2026, 12, 10);

        // 1. Specialty + relative date (ngày mai) + morning session + explicit time (9h30)
        var dalQuery = AssistantQueryExtractor.Extract(
            "Ngày mai buổi sáng khám Da liễu lúc 9h30 có bác sĩ nào trống?",
            nowVn,
            specialties,
            clinicDoctors);
        Require(dalQuery.Intent == AssistantIntent.ScheduleSearch, "Truy vấn Da liễu phải là ScheduleSearch.");
        Require(dalQuery.SpecialtyId == 3 && dalQuery.SpecialtyName == "Da liễu", $"Mong đợi Da liễu, nhận {dalQuery.SpecialtyName}.");
        Require(dalQuery.Day == today.AddDays(1) && dalQuery.HasExplicitDay, $"Mong đợi ngày mai ({today.AddDays(1)}), nhận {dalQuery.Day}.");
        Require(dalQuery.Session == DaySession.Morning, $"Mong đợi buổi sáng, nhận {dalQuery.Session}.");
        Require(dalQuery.HasExplicitTime && dalQuery.PreferredTime == new TimeOnly(9, 30), $"Mong đợi 09:30, nhận {dalQuery.PreferredTime}.");

        // 2. Tai Mũi Họng + hôm nay + buổi chiều + 2h chiều -> 14:00
        var tmhQuery = AssistantQueryExtractor.Extract(
            "Hôm nay muốn khám Tai Mũi Họng buổi chiều lúc 2h chiều",
            nowVn,
            specialties,
            clinicDoctors);
        Require(tmhQuery.SpecialtyId == 5 && tmhQuery.SpecialtyName == "Tai Mũi Họng", $"Mong đợi Tai Mũi Họng, nhận {tmhQuery.SpecialtyName}.");
        Require(tmhQuery.Day == today && tmhQuery.HasExplicitDay, $"Mong đợi hôm nay ({today}), nhận {tmhQuery.Day}.");
        Require(tmhQuery.Session == DaySession.Afternoon, $"Mong đợi buổi chiều, nhận {tmhQuery.Session}.");
        Require(tmhQuery.HasExplicitTime && tmhQuery.PreferredTime == new TimeOnly(14, 0), $"Mong đợi 14:00 cho '2h chiều', nhận {tmhQuery.PreferredTime}.");

        // 3. Nhi khoa, Nhãn khoa, Nội tổng quát
        var nhiQuery = AssistantQueryExtractor.Extract("Con tôi 5 tuổi khám khoa nào?", nowVn, specialties, clinicDoctors);
        Require(nhiQuery.SpecialtyId == 2 && nhiQuery.SpecialtyName == "Nhi khoa", $"Mong đợi Nhi khoa, nhận {nhiQuery.SpecialtyName}.");

        var matQuery = AssistantQueryExtractor.Extract("Ngày mai khám Nhãn khoa buổi sáng", nowVn, specialties, clinicDoctors);
        Require(matQuery.SpecialtyId == 4 && matQuery.SpecialtyName == "Nhãn khoa (Mắt)", $"Mong đợi Nhãn khoa (Mắt), nhận {matQuery.SpecialtyName}.");

        var ntqQuery = AssistantQueryExtractor.Extract("Hôm nay khám Nội tổng quát", nowVn, specialties, clinicDoctors);
        Require(ntqQuery.SpecialtyId == 1 && ntqQuery.SpecialtyName == "Nội tổng quát", $"Mong đợi Nội tổng quát, nhận {ntqQuery.SpecialtyName}.");

        // 4. Doctor name extraction (and inferred specialty)
        var docQuery = AssistantQueryExtractor.Extract(
            "Tìm lịch khám BS. Nguyễn Minh An ngày mai 9h30",
            nowVn,
            specialties,
            clinicDoctors);
        Require(docQuery.DoctorId == 1 && docQuery.DoctorName == "BS. Nguyễn Minh An", $"Mong đợi BS. Nguyễn Minh An, nhận {docQuery.DoctorName}.");
        Require(docQuery.SpecialtyId == 1 && docQuery.SpecialtyName == "Nội tổng quát", "Phải suy ra chuyên khoa của bác sĩ.");
        Require(docQuery.Day == today.AddDays(1) && docQuery.PreferredTime == new TimeOnly(9, 30), "Phải trích xuất đúng ngày và giờ cùng tên bác sĩ.");

        // 5. FAQ topics: cancel_reschedule and lookup
        var cancelFaq = AssistantQueryExtractor.Extract("Quy định hủy lịch trước mấy tiếng?", nowVn, specialties, clinicDoctors);
        Require(cancelFaq.Intent == AssistantIntent.ClinicFaq && cancelFaq.FaqTopic == "cancel_reschedule",
            $"Mong đợi FAQ cancel_reschedule, nhận {cancelFaq.Intent}/{cancelFaq.FaqTopic}.");

        var lookupFaq = AssistantQueryExtractor.Extract("Tra cứu mã đặt lịch ở đâu?", nowVn, specialties, clinicDoctors);
        Require(lookupFaq.Intent == AssistantIntent.ClinicFaq && lookupFaq.FaqTopic == "lookup",
            $"Mong đợi FAQ lookup, nhận {lookupFaq.Intent}/{lookupFaq.FaqTopic}.");

        // 6. False-positive homograph guards
        var passwordQuery = AssistantQueryExtractor.Extract("Tôi quên mật khẩu đăng nhập tài khoản", nowVn, specialties, clinicDoctors);
        Require(passwordQuery.SpecialtyId is null, $"'mật khẩu' không được nhận nhầm sang Nhãn khoa, nhận {passwordQuery.SpecialtyName}.");

        var unaccentedPasswordQuery = AssistantQueryExtractor.Extract("quen mat khau dang nhap", nowVn, specialties, clinicDoctors);
        Require(unaccentedPasswordQuery.SpecialtyId is null, $"'mat khau' không dấu không được nhận nhầm sang Nhãn khoa, nhận {unaccentedPasswordQuery.SpecialtyName}.");

        var rescheduleSangQuery = AssistantQueryExtractor.Extract("Tôi muốn đổi sang ngày mai", nowVn, specialties, clinicDoctors);
        Require(rescheduleSangQuery.Session == DaySession.All, $"'đổi sang' không được nhận nhầm là buổi sáng, nhận {rescheduleSangQuery.Session}.");

        var unaccentedSangQuery = AssistantQueryExtractor.Extract("muon doi sang ngay mai", nowVn, specialties, clinicDoctors);
        Require(unaccentedSangQuery.Session == DaySession.All, $"'doi sang' không dấu không được nhận nhầm là buổi sáng, nhận {unaccentedSangQuery.Session}.");

        var cutoffDurationQuery = AssistantQueryExtractor.Extract("Quy định hủy lịch trước 2 giờ có mất phí không?", nowVn, specialties, clinicDoctors);
        Require(cutoffDurationQuery.Intent == AssistantIntent.ClinicFaq && cutoffDurationQuery.FaqTopic == "cancel_reschedule",
            "Câu hỏi hủy lịch trước 2 giờ phải là FAQ cancel_reschedule.");
        Require(!cutoffDurationQuery.HasExplicitTime && cutoffDurationQuery.PreferredTime != new TimeOnly(2, 0),
            $"'trước 2 giờ' không được nhận nhầm thành 02:00, nhận {cutoffDurationQuery.PreferredTime} (HasExplicitTime={cutoffDurationQuery.HasExplicitTime}).");
        Require(cutoffDurationQuery.SpecialtyId is null,
            $"'mất phí' không được nhận nhầm sang Nhãn khoa, nhận {cutoffDurationQuery.SpecialtyName}.");
    }

    private static void ExpectSlots(IReadOnlyList<Slot> actual, params (int DoctorId, DateTime Start, DateTime End)[] expected)
    {
        var keys = actual.Select(s => (s.DoctorId, s.Start, s.End)).ToArray();
        Require(keys.SequenceEqual(expected), $"Mong đợi [{string.Join(", ", expected)}], nhận [{string.Join(", ", keys)}].");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
