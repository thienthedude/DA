using CareFlow.Domain;
using Xunit;

namespace CareFlow.Tests.Domain;

public sealed class DomainSchedulingAndPolicyTests
{
    private static readonly DateOnly Day = new(2026, 12, 10);
    private static readonly Doctor[] Doctors =
    [
        new(11, 1, "BS. Nguyễn Minh An", "ThS. BS", 10, "P.101"),
        new(12, 1, "BS. Trần Hoài Thanh", "BS CKI", 8, "P.102"),
        new(21, 2, "BS. Phạm Ngọc Linh", "BS CKII", 12, "P.201")
    ];

    private static DateTime At(int hour, int minute = 0) => Day.ToDateTime(new TimeOnly(hour, minute));

    [Fact]
    public void SlotRanker_ScoresExactMatchAt100_AndBalancesDoctorLoad()
    {
        var criteria = new SearchCriteria(1, null, Day, new TimeOnly(9, 0));
        Shift[] shifts = [new(11, At(8), At(10), 30, Id: 1), new(12, At(8), At(10), 30, Id: 2)];
        Visit[] visits =
        [
            new(11, At(8), At(8, 30), VisitStatus.Confirmed),
            new(11, At(8, 30), At(9), VisitStatus.Pending),
            new(11, At(9, 30), At(10), VisitStatus.Confirmed)
        ];

        var slots = SlotRanker.Suggest(criteria, Doctors, shifts, visits, At(7));
        Assert.Equal(12, slots[0].DoctorId);
        Assert.Equal(100, slots[0].MatchScore);
        Assert.True(slots[0].MatchScore > slots[1].MatchScore);
    }

    [Fact]
    public void SlotRanker_SuggestWithFallback_FindsNearestUpcomingDays()
    {
        var criteria = new SearchCriteria(1, null, Day, new TimeOnly(9, 0));
        var nextDay = Day.AddDays(1);
        Shift[] shifts =
        [
            new(11, At(9), At(9, 30), 30, Id: 1),
            new(11, nextDay.ToDateTime(new TimeOnly(8, 30)), nextDay.ToDateTime(new TimeOnly(10, 0)), 30, Id: 2)
        ];
        Visit[] visits = [new(11, At(9), At(9, 30), VisitStatus.Confirmed)];

        var res = SlotRanker.SuggestWithFallback(criteria, Doctors, shifts, visits, At(7));
        Assert.Empty(res.Slots);
        Assert.True(res.UsedFallback);
        Assert.Equal(3, res.FallbackSlots.Count);
        Assert.Equal(nextDay.ToDateTime(new TimeOnly(9, 0)), res.FallbackSlots[0].Start);
    }

    [Fact]
    public void BookingPolicy_EnforcesTwoHourCutoff_ShiftProtection_AndRelativeWindow()
    {
        Assert.True(BookingPolicy.CanPatientCancelOrReschedule(VisitStatus.Confirmed, At(10, 0), At(8, 0)).Allowed);
        Assert.False(BookingPolicy.CanPatientCancelOrReschedule(VisitStatus.Confirmed, At(10, 0), At(8, 1)).Allowed);

        Visit[] active = [new(11, At(9, 0), At(9, 30), VisitStatus.Confirmed)];
        Assert.False(BookingPolicy.CanDeleteShift(active).Allowed);
        Assert.False(BookingPolicy.CanUpdateShift(new(11, At(8, 0), At(9, 0), 30), active).Allowed);
        Assert.True(BookingPolicy.CanUpdateShift(new(11, At(8, 0), At(12, 0), 30), active).Allowed);

        Assert.Contains("Còn 1 giờ", BookingPolicy.FormatRelativeWindow(At(10, 0), At(10, 30), At(8, 30)));
        Assert.Equal("Đang trong giờ khám", BookingPolicy.FormatRelativeWindow(At(10, 0), At(10, 30), At(10, 15)));
    }
}
