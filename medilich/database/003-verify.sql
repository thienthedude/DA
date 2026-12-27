-- Kiểm tra chỉ đọc, trên bộ mẫu nguyên trạng.
SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM medilich.SeedHistory WHERE SeedName = 'PI42-M0-v1')
    THROW 51100, N'Chưa nạp bộ mẫu.', 1;
DECLARE @Users int = (SELECT COUNT(*) FROM medilich.AppUser);
DECLARE @Specialties int = (SELECT COUNT(*) FROM medilich.Specialty);
DECLARE @Doctors int = (SELECT COUNT(*) FROM medilich.Doctor);
DECLARE @Patients int = (SELECT COUNT(*) FROM medilich.Patient);
DECLARE @Shifts int = (SELECT COUNT(*) FROM medilich.Shift);
DECLARE @Visits int = (SELECT COUNT(*) FROM medilich.Visit);
SELECT @Users AS AppUsers, @Specialties AS Specialties, @Doctors AS Doctors,
       @Patients AS Patients, @Shifts AS Shifts, @Visits AS Visits;
SELECT RoleCode, COUNT(*) AS AppUsers FROM medilich.AppUser GROUP BY RoleCode ORDER BY RoleCode;
SELECT Status, COUNT(*) AS Visits FROM medilich.Visit GROUP BY Status ORDER BY Status;
SELECT CAST([Start] AS date) AS LocalDay, COUNT(*) AS Visits
FROM medilich.Visit GROUP BY CAST([Start] AS date) ORDER BY LocalDay;

IF @Users <> 61 OR @Specialties <> 5 OR @Doctors <> 10 OR @Patients <> 50 OR @Shifts <> 50 OR @Visits <> 100
    THROW 51101, N'Sai quy mô bộ dữ liệu PI 4.2.', 1;
IF (SELECT COUNT(*) FROM medilich.AppUser WHERE RoleCode = 'Admin') <> 1
   OR (SELECT COUNT(*) FROM medilich.AppUser WHERE RoleCode = 'Doctor') <> 10
   OR (SELECT COUNT(*) FROM medilich.AppUser WHERE RoleCode = 'Patient') <> 50
   OR EXISTS (SELECT 1 FROM medilich.AppUser WHERE IsEnabled = 1 OR AuthSubject IS NOT NULL)
    THROW 51102, N'Sai phân bố vai trò hoặc trạng thái tài khoản mẫu.', 1;
IF (SELECT COUNT(*) FROM medilich.Visit WHERE Status = 'Pending') <> 34
   OR (SELECT COUNT(*) FROM medilich.Visit WHERE Status = 'Confirmed') <> 33
   OR (SELECT COUNT(*) FROM medilich.Visit WHERE Status = 'Cancelled') <> 33
    THROW 51103, N'Sai phân bố trạng thái hẹn.', 1;
IF (SELECT COUNT(DISTINCT CAST([Start] AS date)) FROM medilich.Visit) <> 5
   OR (SELECT COUNT(DISTINCT DATEDIFF(minute,[Start],PreferredAt)) FROM medilich.Visit) <> 3
   OR (SELECT COUNT(DISTINCT DurationMinutes) FROM medilich.Shift) <> 2
    THROW 51104, N'Thiếu tình huống khác ngày, giờ mong muốn hoặc thời lượng.', 1;
IF EXISTS (
    SELECT 1 FROM medilich.Visit v JOIN medilich.Shift s ON s.Id = v.ShiftId
    WHERE v.DoctorId <> s.DoctorId OR v.[Start] < s.[Start] OR v.[End] > s.[End]
       OR DATEDIFF(second,v.[Start],v.[End]) <> s.DurationMinutes * 60
       OR DATEDIFF(second,s.[Start],v.[Start]) % (s.DurationMinutes * 60) <> 0
)
    THROW 51105, N'Lịch mẫu không nằm đúng khung của ca.', 1;
IF EXISTS (
    SELECT 1 FROM medilich.Visit a JOIN medilich.Visit b
      ON a.DoctorId = b.DoctorId AND a.Id < b.Id AND a.[Start] < b.[End] AND b.[Start] < a.[End]
    WHERE a.Status IN ('Pending','Confirmed') AND b.Status IN ('Pending','Confirmed')
)
    THROW 51106, N'Có hai hẹn giữ chỗ giao nhau của một bác sĩ.', 1;

PRINT N'Đã kiểm tra bộ mẫu PI42-M0-v1.';
