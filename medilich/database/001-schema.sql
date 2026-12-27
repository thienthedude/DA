-- SQL Server 2019+. Chạy trong CSDL riêng của đồ án.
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
    IF SCHEMA_ID(N'medilich') IS NULL EXEC(N'CREATE SCHEMA medilich AUTHORIZATION dbo;');

    IF OBJECT_ID(N'medilich.Specialty', N'U') IS NULL
        CREATE TABLE medilich.Specialty (
            Id int IDENTITY PRIMARY KEY,
            Name nvarchar(100) NOT NULL UNIQUE CHECK (LEN(LTRIM(Name)) > 0)
        );
    IF OBJECT_ID(N'medilich.Doctor', N'U') IS NULL
        CREATE TABLE medilich.Doctor (
            Id int IDENTITY PRIMARY KEY,
            SpecialtyId int NOT NULL REFERENCES medilich.Specialty(Id),
            Name nvarchar(120) NOT NULL CHECK (LEN(LTRIM(Name)) > 0)
        );
    IF OBJECT_ID(N'medilich.Patient', N'U') IS NULL
        CREATE TABLE medilich.Patient (
            Id int IDENTITY PRIMARY KEY,
            Name nvarchar(120) NOT NULL CHECK (LEN(LTRIM(Name)) > 0)
        );
    IF OBJECT_ID(N'medilich.AppRole', N'U') IS NULL
        CREATE TABLE medilich.AppRole (
            Code varchar(7) COLLATE Latin1_General_100_BIN2 PRIMARY KEY,
            CHECK (Code IN ('Admin','Doctor','Patient') AND DATALENGTH(Code) = LEN(Code))
        );

    INSERT INTO medilich.AppRole (Code)
    SELECT r.Code FROM (VALUES ('Admin'), ('Doctor'), ('Patient')) r(Code)
    WHERE NOT EXISTS (SELECT 1 FROM medilich.AppRole a WHERE a.Code = r.Code);

    IF OBJECT_ID(N'medilich.AppUser', N'U') IS NULL
        CREATE TABLE medilich.AppUser (
            Id int IDENTITY PRIMARY KEY,
            UserName nvarchar(100) NOT NULL UNIQUE CHECK (LEN(LTRIM(UserName)) > 0),
            RoleCode varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL REFERENCES medilich.AppRole(Code),
            DoctorId int NULL REFERENCES medilich.Doctor(Id),
            PatientId int NULL REFERENCES medilich.Patient(Id),
            AuthSubject nvarchar(256) COLLATE Latin1_General_100_BIN2 NULL,
            IsEnabled bit NOT NULL DEFAULT (0),
            CHECK ((AuthSubject IS NULL AND IsEnabled = 0)
                OR (AuthSubject IS NOT NULL AND LEN(LTRIM(AuthSubject)) > 0)),
            CHECK (DATALENGTH(RoleCode) = LEN(RoleCode) AND (
                (RoleCode = 'Admin' AND DoctorId IS NULL AND PatientId IS NULL)
                OR (RoleCode = 'Doctor' AND DoctorId IS NOT NULL AND PatientId IS NULL)
                OR (RoleCode = 'Patient' AND DoctorId IS NULL AND PatientId IS NOT NULL)
            ))
        );

    IF OBJECT_ID(N'medilich.Shift', N'U') IS NULL
        CREATE TABLE medilich.Shift (
            Id int IDENTITY PRIMARY KEY,
            DoctorId int NOT NULL REFERENCES medilich.Doctor(Id),
            [Start] datetime2(0) NOT NULL,
            [End] datetime2(0) NOT NULL,
            DurationMinutes int NOT NULL,
            UNIQUE (Id, DoctorId),
            CHECK ([Start] < [End] AND CAST([Start] AS date) = CAST([End] AS date)),
            CHECK (DurationMinutes BETWEEN 1 AND DATEDIFF_BIG(second, [Start], [End]) / 60)
        );
    IF OBJECT_ID(N'medilich.Visit', N'U') IS NULL
        CREATE TABLE medilich.Visit (
            Id int IDENTITY PRIMARY KEY,
            PatientId int NOT NULL REFERENCES medilich.Patient(Id),
            DoctorId int NOT NULL,
            ShiftId int NOT NULL,
            [Start] datetime2(0) NOT NULL,
            [End] datetime2(0) NOT NULL,
            PreferredAt datetime2(0) NOT NULL,
            Status varchar(9) COLLATE Latin1_General_100_BIN2 NOT NULL,
            FOREIGN KEY (ShiftId, DoctorId) REFERENCES medilich.Shift(Id, DoctorId),
            CHECK ([Start] < [End] AND CAST([Start] AS date) = CAST([End] AS date)),
            CHECK (Status IN ('Pending','Confirmed','Cancelled') AND DATALENGTH(Status) = LEN(Status))
        );

    IF OBJECT_ID(N'medilich.SeedHistory', N'U') IS NULL
        CREATE TABLE medilich.SeedHistory (
            SeedName varchar(64) PRIMARY KEY, AppliedUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()
        );

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.AppUser') AND name = N'UX_AppUser_Doctor')
        CREATE UNIQUE INDEX UX_AppUser_Doctor ON medilich.AppUser(DoctorId) WHERE DoctorId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.AppUser') AND name = N'UX_AppUser_Patient')
        CREATE UNIQUE INDEX UX_AppUser_Patient ON medilich.AppUser(PatientId) WHERE PatientId IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.AppUser') AND name = N'UX_AppUser_AuthSubject')
        CREATE UNIQUE INDEX UX_AppUser_AuthSubject ON medilich.AppUser(AuthSubject) WHERE AuthSubject IS NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.Doctor') AND name = N'IX_Doctor_Specialty')
        CREATE INDEX IX_Doctor_Specialty ON medilich.Doctor(SpecialtyId, Id) INCLUDE (Name);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.Shift') AND name = N'IX_Shift_Doctor_Start')
        CREATE INDEX IX_Shift_Doctor_Start ON medilich.Shift(DoctorId, [Start]) INCLUDE ([End], DurationMinutes);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.Visit') AND name = N'IX_Visit_Doctor_Start')
        CREATE INDEX IX_Visit_Doctor_Start ON medilich.Visit(DoctorId, [Start]) INCLUDE ([End], Status);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.Visit') AND name = N'IX_Visit_Patient_Start')
        CREATE INDEX IX_Visit_Patient_Start ON medilich.Visit(PatientId, [Start]);

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
