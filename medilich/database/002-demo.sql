-- Bộ dữ liệu thử độc lập với dữ liệu trong bộ nhớ của Web Development.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000, N'Hãy chọn CSDL riêng của đồ án.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
    IF EXISTS (SELECT 1 FROM medilich.SeedHistory WITH (UPDLOCK,HOLDLOCK) WHERE SeedName = 'PI42-M0-v1')
    BEGIN
        COMMIT TRANSACTION;
        PRINT N'Bộ mẫu đã được nạp.';
        RETURN;
    END;
    IF EXISTS (SELECT 1 FROM medilich.AppUser) OR EXISTS (SELECT 1 FROM medilich.Specialty)
        OR EXISTS (SELECT 1 FROM medilich.Patient)
        THROW 51001, N'Hãy dùng CSDL thử mới cho lần nạp bộ mẫu đầu tiên.', 1;

    DECLARE @FirstDay date = '20261203';
    DECLARE @Numbers TABLE (N int PRIMARY KEY, Suffix char(2) NOT NULL);
    INSERT INTO @Numbers (N, Suffix)
    SELECT n.Value, RIGHT('0' + CONVERT(varchar(2), n.Value), 2)
    FROM (VALUES (0),(10),(20),(30),(40)) tens(Base)
    CROSS JOIN (VALUES (1),(2),(3),(4),(5),(6),(7),(8),(9),(10)) units(Unit)
    CROSS APPLY (VALUES (tens.Base + units.Unit)) n(Value);

    DECLARE @Specialties TABLE (N int PRIMARY KEY, Name nvarchar(100) NOT NULL);
    INSERT INTO @Specialties (N, Name) VALUES (1,N'Nội tổng quát'),(2,N'Nhi'),(3,N'Da liễu'),
        (4,N'Mắt'),(5,N'Tai mũi họng');
    INSERT INTO medilich.Specialty (Name) SELECT Name FROM @Specialties;
    INSERT INTO medilich.Doctor (SpecialtyId, Name)
    SELECT s.Id, CONCAT(N'Bác sĩ mẫu ', n.Suffix)
    FROM @Numbers n JOIN @Specialties spec ON spec.N = 1 + (n.N - 1) % 5
    JOIN medilich.Specialty s ON s.Name = spec.Name WHERE n.N <= 10;
    INSERT INTO medilich.Patient (Name)
    SELECT CONCAT(N'Bệnh nhân mẫu ', Suffix) FROM @Numbers;

    INSERT INTO medilich.AppUser (UserName,RoleCode) VALUES (N'demo.admin','Admin');
    INSERT INTO medilich.AppUser (UserName,RoleCode,DoctorId)
    SELECT CONCAT(N'demo.doctor.', n.Suffix), 'Doctor', d.Id
    FROM @Numbers n JOIN medilich.Doctor d ON d.Name = CONCAT(N'Bác sĩ mẫu ', n.Suffix);
    INSERT INTO medilich.AppUser (UserName,RoleCode,PatientId)
    SELECT CONCAT(N'demo.patient.', n.Suffix), 'Patient', p.Id
    FROM @Numbers n JOIN medilich.Patient p ON p.Name = CONCAT(N'Bệnh nhân mẫu ', n.Suffix);

    -- Năm ngày, mỗi bác sĩ một ca/ngày. Ca đầu của BS 01 chỉ có hai khung.
    INSERT INTO medilich.Shift (DoctorId,[Start],[End],DurationMinutes)
    SELECT d.Id, DATEADD(hour,8,localDay.Midnight),
           DATEADD(hour,CASE WHEN n.N = 1 AND days.N = 0 THEN 9 ELSE 12 END,localDay.Midnight),
           CASE WHEN n.N % 2 = 1 THEN 30 ELSE 20 END
    FROM @Numbers n JOIN medilich.Doctor d ON d.Name = CONCAT(N'Bác sĩ mẫu ', n.Suffix)
    CROSS JOIN (VALUES (0),(1),(2),(3),(4)) days(N)
    CROSS APPLY (VALUES (DATEADD(day,days.N,CONVERT(datetime2(0),@FirstDay)))) localDay(Midnight);

    INSERT INTO medilich.Visit (PatientId,DoctorId,ShiftId,[Start],[End],PreferredAt,Status)
    SELECT p.Id, s.DoctorId, s.Id, slotStart.Value, DATEADD(minute,s.DurationMinutes,slotStart.Value),
           DATEADD(minute,CASE (n.N + pos.N) % 3 WHEN 0 THEN -15 WHEN 1 THEN 0 ELSE 25 END,slotStart.Value),
           CASE WHEN n.N = 1 AND localDay.N = 0 AND pos.N = 0 THEN 'Pending'
                WHEN n.N = 1 AND localDay.N = 0 AND pos.N = 1 THEN 'Confirmed'
                WHEN (n.N + localDay.N + pos.N) % 3 = 0 THEN 'Pending'
                WHEN (n.N + localDay.N + pos.N) % 3 = 1 THEN 'Confirmed'
                ELSE 'Cancelled' END
    FROM medilich.Shift s
    JOIN medilich.Doctor d ON d.Id = s.DoctorId
    JOIN @Numbers n ON d.Name = CONCAT(N'Bác sĩ mẫu ', n.Suffix)
    CROSS JOIN (VALUES (0),(1)) pos(N)
    CROSS APPLY (VALUES (DATEDIFF(day,@FirstDay,s.[Start]))) localDay(N)
    CROSS APPLY (VALUES (DATEADD(minute,pos.N * s.DurationMinutes,s.[Start]))) slotStart(Value)
    JOIN @Numbers patientNo ON patientNo.N = 1 + (localDay.N * 20 + (n.N - 1) * 2 + pos.N) % 50
    JOIN medilich.Patient p ON p.Name = CONCAT(N'Bệnh nhân mẫu ', patientNo.Suffix);

    INSERT INTO medilich.SeedHistory (SeedName) VALUES ('PI42-M0-v1');
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
