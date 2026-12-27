-- CareFlow SQL Server 2019+ Schema (H01 · Chặt chẽ · Chống xung đột + AuditLog)
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000, N'Hãy chọn CSDL riêng của đồ án CareFlow.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
    IF SCHEMA_ID(N'careflow') IS NULL EXEC(N'CREATE SCHEMA careflow AUTHORIZATION dbo;');

    IF OBJECT_ID(N'careflow.Specialty', N'U') IS NULL
        CREATE TABLE careflow.Specialty (
            Id int IDENTITY PRIMARY KEY,
            Name nvarchar(100) NOT NULL UNIQUE CHECK (LEN(LTRIM(Name)) > 0),
            Code nvarchar(32) NOT NULL DEFAULT (N''),
            Description nvarchar(400) NOT NULL DEFAULT (N''),
            IconKey nvarchar(40) NOT NULL DEFAULT (N'stethoscope'),
            ConcurrencyStamp nvarchar(64) NOT NULL DEFAULT (CONVERT(nvarchar(64), NEWID()))
        );

    IF OBJECT_ID(N'careflow.Doctor', N'U') IS NULL
        CREATE TABLE careflow.Doctor (
            Id int IDENTITY PRIMARY KEY,
            SpecialtyId int NOT NULL REFERENCES careflow.Specialty(Id),
            Name nvarchar(120) NOT NULL CHECK (LEN(LTRIM(Name)) > 0),
            Title nvarchar(80) NOT NULL DEFAULT (N'Bác sĩ chuyên khoa'),
            YearsExperience int NOT NULL DEFAULT (5),
            ClinicRoom nvarchar(40) NOT NULL DEFAULT (N'P.101'),
            Bio nvarchar(500) NOT NULL DEFAULT (N''),
            IsActive bit NOT NULL DEFAULT (1),
            ConcurrencyStamp nvarchar(64) NOT NULL DEFAULT (CONVERT(nvarchar(64), NEWID()))
        );

    IF OBJECT_ID(N'careflow.Patient', N'U') IS NULL
        CREATE TABLE careflow.Patient (
            Id int IDENTITY PRIMARY KEY,
            Name nvarchar(120) NOT NULL CHECK (LEN(LTRIM(Name)) > 0),
            DateOfBirth date NULL,
            Gender nvarchar(20) NOT NULL DEFAULT (N'Khác'),
            Phone nvarchar(24) NOT NULL DEFAULT (N''),
            Email nvarchar(150) NOT NULL DEFAULT (N''),
            Address nvarchar(250) NOT NULL DEFAULT (N''),
            Notes nvarchar(500) NOT NULL DEFAULT (N''),
            GuardianUserId int NULL,
            Relationship nvarchar(40) NOT NULL DEFAULT (N''),
            ConcurrencyStamp nvarchar(64) NOT NULL DEFAULT (CONVERT(nvarchar(64), NEWID()))
        );

    IF OBJECT_ID(N'careflow.AppRole', N'U') IS NULL
        CREATE TABLE careflow.AppRole (
            Code varchar(20) COLLATE Latin1_General_100_BIN2 PRIMARY KEY,
            CONSTRAINT CK_AppRole_Code CHECK (Code IN ('Admin','Doctor','Patient','Receptionist') AND DATALENGTH(Code) = LEN(Code))
        );

    -- Idempotent v4 upgrade for existing v3 databases (widen Code & allow Receptionist)
    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'careflow.AppRole') AND name = N'Code' AND max_length < 20)
    BEGIN
        DECLARE @dropSql nvarchar(max) = N'';
        SELECT @dropSql += N'ALTER TABLE careflow.AppUser DROP CONSTRAINT ' + QUOTENAME(fk.name) + N';'
        FROM sys.foreign_keys fk
        WHERE fk.parent_object_id = OBJECT_ID(N'careflow.AppUser') AND fk.referenced_object_id = OBJECT_ID(N'careflow.AppRole');
        SELECT @dropSql += N'ALTER TABLE careflow.AppRole DROP CONSTRAINT ' + QUOTENAME(cc.name) + N';'
        FROM sys.check_constraints cc
        WHERE cc.parent_object_id = OBJECT_ID(N'careflow.AppRole');
        SELECT @dropSql += N'ALTER TABLE careflow.AppUser DROP CONSTRAINT ' + QUOTENAME(cc.name) + N';'
        FROM sys.check_constraints cc
        WHERE cc.parent_object_id = OBJECT_ID(N'careflow.AppUser') AND cc.definition LIKE N'%RoleCode%';
        IF LEN(@dropSql) > 0 EXEC sp_executesql @dropSql;

        DECLARE @pkRole sysname;
        SELECT @pkRole = name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID(N'careflow.AppRole') AND type = 'PK';
        IF @pkRole IS NOT NULL EXEC(N'ALTER TABLE careflow.AppRole DROP CONSTRAINT [' + @pkRole + N'];');

        ALTER TABLE careflow.AppRole ALTER COLUMN Code varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL;
        ALTER TABLE careflow.AppRole ADD CONSTRAINT PK_AppRole PRIMARY KEY (Code);
        ALTER TABLE careflow.AppRole ADD CONSTRAINT CK_AppRole_Code CHECK (Code IN ('Admin','Doctor','Patient','Receptionist') AND DATALENGTH(Code) = LEN(Code));

        IF OBJECT_ID(N'careflow.AppUser', N'U') IS NOT NULL
        BEGIN
            ALTER TABLE careflow.AppUser ALTER COLUMN RoleCode varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL;
            ALTER TABLE careflow.AppUser ADD CONSTRAINT FK_AppUser_AppRole FOREIGN KEY (RoleCode) REFERENCES careflow.AppRole(Code);
            ALTER TABLE careflow.AppUser ADD CONSTRAINT CK_AppUser_RoleLinks CHECK (
                (RoleCode = 'Admin' AND DoctorId IS NULL AND PatientId IS NULL)
                OR (RoleCode = 'Receptionist' AND DoctorId IS NULL AND PatientId IS NULL)
                OR (RoleCode = 'Doctor' AND DoctorId IS NOT NULL AND PatientId IS NULL)
                OR (RoleCode = 'Patient' AND DoctorId IS NULL AND PatientId IS NOT NULL)
            );
        END
    END;

    INSERT INTO careflow.AppRole (Code)
    SELECT r.Code FROM (VALUES ('Admin'), ('Doctor'), ('Patient'), ('Receptionist')) r(Code)
    WHERE NOT EXISTS (SELECT 1 FROM careflow.AppRole a WHERE a.Code = r.Code);

    IF OBJECT_ID(N'careflow.AppUser', N'U') IS NULL
        CREATE TABLE careflow.AppUser (
            Id int IDENTITY PRIMARY KEY,
            UserName nvarchar(100) NOT NULL UNIQUE CHECK (LEN(LTRIM(UserName)) > 0),
            PasswordHash nvarchar(512) NOT NULL DEFAULT (N''),
            FullName nvarchar(120) NOT NULL DEFAULT (N''),
            Email nvarchar(150) NOT NULL DEFAULT (N''),
            RoleCode varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL REFERENCES careflow.AppRole(Code),
            DoctorId int NULL REFERENCES careflow.Doctor(Id),
            PatientId int NULL REFERENCES careflow.Patient(Id),
            AuthSubject nvarchar(256) COLLATE Latin1_General_100_BIN2 NULL,
            IsEnabled bit NOT NULL DEFAULT (1),
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT CK_AppUser_RoleLinks CHECK (
                (RoleCode = 'Admin' AND DoctorId IS NULL AND PatientId IS NULL)
                OR (RoleCode = 'Receptionist' AND DoctorId IS NULL AND PatientId IS NULL)
                OR (RoleCode = 'Doctor' AND DoctorId IS NOT NULL AND PatientId IS NULL)
                OR (RoleCode = 'Patient' AND DoctorId IS NULL AND PatientId IS NOT NULL)
            )
        );

    IF OBJECT_ID(N'careflow.Shift', N'U') IS NULL
        CREATE TABLE careflow.Shift (
            Id int IDENTITY PRIMARY KEY,
            DoctorId int NOT NULL REFERENCES careflow.Doctor(Id),
            [Start] datetime2(0) NOT NULL,
            [End] datetime2(0) NOT NULL,
            DurationMinutes int NOT NULL,
            ClinicRoom nvarchar(40) NOT NULL DEFAULT (N''),
            ConcurrencyStamp nvarchar(64) NOT NULL DEFAULT (CONVERT(nvarchar(64), NEWID())),
            UNIQUE (Id, DoctorId),
            CHECK ([Start] < [End] AND CAST([Start] AS date) = CAST([End] AS date)),
            CHECK (DurationMinutes BETWEEN 5 AND DATEDIFF_BIG(second, [Start], [End]) / 60)
        );

    IF OBJECT_ID(N'careflow.Visit', N'U') IS NULL
        CREATE TABLE careflow.Visit (
            Id int IDENTITY PRIMARY KEY,
            BookingCode nvarchar(32) NOT NULL UNIQUE,
            PatientId int NOT NULL REFERENCES careflow.Patient(Id),
            DoctorId int NOT NULL,
            ShiftId int NOT NULL,
            [Start] datetime2(0) NOT NULL,
            [End] datetime2(0) NOT NULL,
            PreferredAt datetime2(0) NOT NULL,
            Status varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Reason nvarchar(400) NOT NULL DEFAULT (N''),
            CancelReason nvarchar(400) NULL,
            MatchScore int NOT NULL DEFAULT (100),
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            UpdatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            CheckedInAtUtc datetime2(0) NULL,
            QueueNumber int NULL,
            Rating int NULL,
            RatingComment nvarchar(300) NULL,
            StartedAtUtc datetime2(0) NULL,
            CompletedAtUtc datetime2(0) NULL,
            Diagnosis nvarchar(1000) NULL,
            DoctorAdvice nvarchar(2000) NULL,
            FollowUpDate date NULL,
            ConcurrencyStamp nvarchar(64) NOT NULL DEFAULT (CONVERT(nvarchar(64), NEWID())),
            FOREIGN KEY (ShiftId, DoctorId) REFERENCES careflow.Shift(Id, DoctorId),
            CHECK ([Start] < [End] AND CAST([Start] AS date) = CAST([End] AS date)),
            CONSTRAINT CK_Visit_Status CHECK (Status IN ('Pending','Confirmed','Cancelled','InProgress','Completed','NoShow') AND DATALENGTH(Status) = LEN(Status))
        );

    -- Idempotent v4 upgrade for existing v3 databases (widen Visit.Status & allow 6 clinical statuses)
    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'careflow.Visit') AND name = N'Status' AND max_length < 20)
    BEGIN
        DECLARE @dropVisitSql nvarchar(max) = N'';
        SELECT @dropVisitSql += N'ALTER TABLE careflow.Visit DROP CONSTRAINT ' + QUOTENAME(cc.name) + N';'
        FROM sys.check_constraints cc
        WHERE cc.parent_object_id = OBJECT_ID(N'careflow.Visit') AND cc.definition LIKE N'%Status%';
        IF LEN(@dropVisitSql) > 0 EXEC sp_executesql @dropVisitSql;
        IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Visit') AND name = N'IX_Visit_Doctor_Start')
            DROP INDEX IX_Visit_Doctor_Start ON careflow.Visit;

        ALTER TABLE careflow.Visit ALTER COLUMN Status varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL;
        ALTER TABLE careflow.Visit ADD CONSTRAINT CK_Visit_Status CHECK (Status IN ('Pending','Confirmed','Cancelled','InProgress','Completed','NoShow') AND DATALENGTH(Status) = LEN(Status));
    END;

    IF OBJECT_ID(N'careflow.AuditLog', N'U') IS NULL
        CREATE TABLE careflow.AuditLog (
            Id int IDENTITY PRIMARY KEY,
            OccurredAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            ActorUserId int NULL,
            ActorUserName nvarchar(100) NOT NULL,
            ActorRole varchar(20) NOT NULL,
            Action nvarchar(64) NOT NULL,
            EntityType nvarchar(40) NOT NULL,
            EntityRef nvarchar(64) NOT NULL,
            Summary nvarchar(500) NOT NULL
        );

    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'careflow.AuditLog') AND name = N'ActorRole' AND max_length < 20)
        ALTER TABLE careflow.AuditLog ALTER COLUMN ActorRole varchar(20) NOT NULL;

    IF COL_LENGTH(N'careflow.Patient', N'GuardianUserId') IS NULL
        ALTER TABLE careflow.Patient ADD GuardianUserId int NULL;
    IF COL_LENGTH(N'careflow.Patient', N'Relationship') IS NULL
        ALTER TABLE careflow.Patient ADD Relationship nvarchar(40) NOT NULL DEFAULT (N'');
    IF COL_LENGTH(N'careflow.Visit', N'CheckedInAtUtc') IS NULL
        ALTER TABLE careflow.Visit ADD CheckedInAtUtc datetime2(0) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'QueueNumber') IS NULL
        ALTER TABLE careflow.Visit ADD QueueNumber int NULL;
    IF COL_LENGTH(N'careflow.Visit', N'Rating') IS NULL
        ALTER TABLE careflow.Visit ADD Rating int NULL;
    IF COL_LENGTH(N'careflow.Visit', N'RatingComment') IS NULL
        ALTER TABLE careflow.Visit ADD RatingComment nvarchar(300) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'StartedAtUtc') IS NULL
        ALTER TABLE careflow.Visit ADD StartedAtUtc datetime2(0) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'CompletedAtUtc') IS NULL
        ALTER TABLE careflow.Visit ADD CompletedAtUtc datetime2(0) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'Diagnosis') IS NULL
        ALTER TABLE careflow.Visit ADD Diagnosis nvarchar(1000) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'DoctorAdvice') IS NULL
        ALTER TABLE careflow.Visit ADD DoctorAdvice nvarchar(2000) NULL;
    IF COL_LENGTH(N'careflow.Visit', N'FollowUpDate') IS NULL
        ALTER TABLE careflow.Visit ADD FollowUpDate date NULL;

    IF OBJECT_ID(N'careflow.Notification', N'U') IS NULL
        CREATE TABLE careflow.Notification (
            Id int IDENTITY PRIMARY KEY,
            UserId int NOT NULL REFERENCES careflow.AppUser(Id) ON DELETE CASCADE,
            Title nvarchar(160) NOT NULL,
            Body nvarchar(500) NOT NULL,
            LinkUrl nvarchar(260) NULL,
            Category varchar(24) NOT NULL DEFAULT ('info'),
            IsRead bit NOT NULL DEFAULT (0),
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()
        );

    IF OBJECT_ID(N'careflow.WaitlistEntry', N'U') IS NULL
        CREATE TABLE careflow.WaitlistEntry (
            Id int IDENTITY PRIMARY KEY,
            PatientId int NOT NULL REFERENCES careflow.Patient(Id) ON DELETE CASCADE,
            SpecialtyId int NOT NULL REFERENCES careflow.Specialty(Id),
            DoctorId int NULL REFERENCES careflow.Doctor(Id),
            TargetDay date NOT NULL,
            PreferredSession varchar(16) NOT NULL DEFAULT ('All'),
            Status varchar(16) NOT NULL DEFAULT ('Waiting'),
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            NotifiedAtUtc datetime2(0) NULL
        );

    IF OBJECT_ID(N'careflow.DoctorBlockout', N'U') IS NULL
        CREATE TABLE careflow.DoctorBlockout (
            Id int IDENTITY PRIMARY KEY,
            DoctorId int NOT NULL REFERENCES careflow.Doctor(Id) ON DELETE CASCADE,
            [Start] datetime2(0) NOT NULL,
            [End] datetime2(0) NOT NULL,
            Reason nvarchar(300) NOT NULL DEFAULT (N''),
            CreatedByUserId int NULL,
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),
            CHECK ([Start] < [End])
        );

    IF OBJECT_ID(N'careflow.OutboxMessage', N'U') IS NULL
        CREATE TABLE careflow.OutboxMessage (
            Id int IDENTITY PRIMARY KEY,
            VisitId int NULL,
            RecipientUserId int NULL,
            Channel varchar(16) NOT NULL DEFAULT ('Email'),
            RecipientAddress nvarchar(160) NOT NULL DEFAULT (N''),
            Subject nvarchar(200) NOT NULL,
            Body nvarchar(1000) NOT NULL,
            ReminderType varchar(24) NOT NULL DEFAULT ('Manual'),
            Status varchar(24) NOT NULL DEFAULT ('Delivered'),
            CreatedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()
        );

    IF OBJECT_ID(N'careflow.SeedHistory', N'U') IS NULL
        CREATE TABLE careflow.SeedHistory (
            SeedName varchar(64) PRIMARY KEY,
            AppliedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()
        );

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Doctor') AND name = N'IX_Doctor_Specialty')
        CREATE INDEX IX_Doctor_Specialty ON careflow.Doctor(SpecialtyId, Id);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Shift') AND name = N'IX_Shift_Doctor_Start')
        CREATE INDEX IX_Shift_Doctor_Start ON careflow.Shift(DoctorId, [Start]);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.AppUser') AND name = N'UX_AppUser_DoctorId')
        CREATE UNIQUE INDEX UX_AppUser_DoctorId ON careflow.AppUser(DoctorId) WHERE DoctorId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.AppUser') AND name = N'UX_AppUser_PatientId')
        CREATE UNIQUE INDEX UX_AppUser_PatientId ON careflow.AppUser(PatientId) WHERE PatientId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.AppUser') AND name = N'UX_AppUser_AuthSubject')
        CREATE UNIQUE INDEX UX_AppUser_AuthSubject ON careflow.AppUser(AuthSubject) WHERE AuthSubject IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Visit') AND name = N'IX_Visit_Doctor_Start')
        CREATE INDEX IX_Visit_Doctor_Start ON careflow.Visit(DoctorId, [Start]) INCLUDE ([End], Status);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Visit') AND name = N'IX_Visit_Patient_Start')
        CREATE INDEX IX_Visit_Patient_Start ON careflow.Visit(PatientId, [Start]);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.AuditLog') AND name = N'IX_AuditLog_OccurredAt')
        CREATE INDEX IX_AuditLog_OccurredAt ON careflow.AuditLog(OccurredAtUtc DESC);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Notification') AND name = N'IX_Notification_User_Read')
        CREATE INDEX IX_Notification_User_Read ON careflow.Notification(UserId, IsRead, CreatedAtUtc DESC);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.WaitlistEntry') AND name = N'IX_Waitlist_Specialty_Day')
        CREATE INDEX IX_Waitlist_Specialty_Day ON careflow.WaitlistEntry(SpecialtyId, TargetDay, Status);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.WaitlistEntry') AND name = N'IX_Waitlist_Patient_Day')
        CREATE INDEX IX_Waitlist_Patient_Day ON careflow.WaitlistEntry(PatientId, TargetDay);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.DoctorBlockout') AND name = N'IX_DoctorBlockout_Doctor_Start')
        CREATE INDEX IX_DoctorBlockout_Doctor_Start ON careflow.DoctorBlockout(DoctorId, [Start]);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.Patient') AND name = N'IX_Patient_GuardianUserId')
        CREATE INDEX IX_Patient_GuardianUserId ON careflow.Patient(GuardianUserId) WHERE GuardianUserId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'careflow.OutboxMessage') AND name = N'UX_Outbox_Visit_Reminder')
        CREATE UNIQUE INDEX UX_Outbox_Visit_Reminder ON careflow.OutboxMessage(VisitId, ReminderType) WHERE VisitId IS NOT NULL;

    COMMIT TRANSACTION;
    PRINT N'Đã khởi tạo lược đồ CareFlow thành công.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
