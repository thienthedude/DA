-- Nâng cấp lược đồ SQL Server từ M0 (001-schema.sql) lên bản đầy đủ H01.
-- Script chạy lặp lại an toàn (idempotent) trên CSDL riêng của đồ án.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000, N'Hãy chọn CSDL riêng của đồ án.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Mở rộng medilich.Specialty
    IF COL_LENGTH(N'medilich.Specialty', N'Code') IS NULL
        ALTER TABLE medilich.Specialty ADD Code nvarchar(32) NOT NULL CONSTRAINT DF_Specialty_Code DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Specialty', N'Description') IS NULL
        ALTER TABLE medilich.Specialty ADD Description nvarchar(400) NOT NULL CONSTRAINT DF_Specialty_Desc DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Specialty', N'IconKey') IS NULL
        ALTER TABLE medilich.Specialty ADD IconKey nvarchar(40) NOT NULL CONSTRAINT DF_Specialty_Icon DEFAULT (N'stethoscope');

    -- 2. Mở rộng medilich.Doctor
    IF COL_LENGTH(N'medilich.Doctor', N'Title') IS NULL
        ALTER TABLE medilich.Doctor ADD Title nvarchar(80) NOT NULL CONSTRAINT DF_Doctor_Title DEFAULT (N'Bác sĩ chuyên khoa');
    IF COL_LENGTH(N'medilich.Doctor', N'YearsExperience') IS NULL
        ALTER TABLE medilich.Doctor ADD YearsExperience int NOT NULL CONSTRAINT DF_Doctor_Years DEFAULT (5);
    IF COL_LENGTH(N'medilich.Doctor', N'ClinicRoom') IS NULL
        ALTER TABLE medilich.Doctor ADD ClinicRoom nvarchar(40) NOT NULL CONSTRAINT DF_Doctor_Room DEFAULT (N'P.101');
    IF COL_LENGTH(N'medilich.Doctor', N'Bio') IS NULL
        ALTER TABLE medilich.Doctor ADD Bio nvarchar(500) NOT NULL CONSTRAINT DF_Doctor_Bio DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Doctor', N'IsActive') IS NULL
        ALTER TABLE medilich.Doctor ADD IsActive bit NOT NULL CONSTRAINT DF_Doctor_Active DEFAULT (1);

    -- 3. Mở rộng medilich.Patient (thông tin hành chính, không lưu chẩn đoán y khoa)
    IF COL_LENGTH(N'medilich.Patient', N'DateOfBirth') IS NULL
        ALTER TABLE medilich.Patient ADD DateOfBirth date NULL;
    IF COL_LENGTH(N'medilich.Patient', N'Gender') IS NULL
        ALTER TABLE medilich.Patient ADD Gender nvarchar(20) NOT NULL CONSTRAINT DF_Patient_Gender DEFAULT (N'Khác');
    IF COL_LENGTH(N'medilich.Patient', N'Phone') IS NULL
        ALTER TABLE medilich.Patient ADD Phone nvarchar(24) NOT NULL CONSTRAINT DF_Patient_Phone DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Patient', N'Email') IS NULL
        ALTER TABLE medilich.Patient ADD Email nvarchar(150) NOT NULL CONSTRAINT DF_Patient_Email DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Patient', N'Address') IS NULL
        ALTER TABLE medilich.Patient ADD Address nvarchar(250) NOT NULL CONSTRAINT DF_Patient_Addr DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Patient', N'Notes') IS NULL
        ALTER TABLE medilich.Patient ADD Notes nvarchar(500) NOT NULL CONSTRAINT DF_Patient_Notes DEFAULT (N'');

    -- 4. Mở rộng medilich.AppUser cho xác thực Cookie + PBKDF2
    IF COL_LENGTH(N'medilich.AppUser', N'PasswordHash') IS NULL
        ALTER TABLE medilich.AppUser ADD PasswordHash nvarchar(512) NOT NULL CONSTRAINT DF_AppUser_Pwd DEFAULT (N'');
    IF COL_LENGTH(N'medilich.AppUser', N'FullName') IS NULL
        ALTER TABLE medilich.AppUser ADD FullName nvarchar(120) NOT NULL CONSTRAINT DF_AppUser_FullName DEFAULT (N'');
    IF COL_LENGTH(N'medilich.AppUser', N'Email') IS NULL
        ALTER TABLE medilich.AppUser ADD Email nvarchar(150) NOT NULL CONSTRAINT DF_AppUser_Email DEFAULT (N'');
    IF COL_LENGTH(N'medilich.AppUser', N'CreatedAtUtc') IS NULL
        ALTER TABLE medilich.AppUser ADD CreatedAtUtc datetime2(0) NOT NULL CONSTRAINT DF_AppUser_Created DEFAULT (SYSUTCDATETIME());

    -- 5. Mở rộng medilich.Shift
    IF COL_LENGTH(N'medilich.Shift', N'ClinicRoom') IS NULL
        ALTER TABLE medilich.Shift ADD ClinicRoom nvarchar(40) NOT NULL CONSTRAINT DF_Shift_Room DEFAULT (N'');

    -- 6. Mở rộng medilich.Visit
    IF COL_LENGTH(N'medilich.Visit', N'BookingCode') IS NULL
        ALTER TABLE medilich.Visit ADD BookingCode nvarchar(32) NOT NULL CONSTRAINT DF_Visit_Code DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Visit', N'Reason') IS NULL
        ALTER TABLE medilich.Visit ADD Reason nvarchar(400) NOT NULL CONSTRAINT DF_Visit_Reason DEFAULT (N'');
    IF COL_LENGTH(N'medilich.Visit', N'CancelReason') IS NULL
        ALTER TABLE medilich.Visit ADD CancelReason nvarchar(400) NULL;
    IF COL_LENGTH(N'medilich.Visit', N'MatchScore') IS NULL
        ALTER TABLE medilich.Visit ADD MatchScore int NOT NULL CONSTRAINT DF_Visit_Score DEFAULT (100);
    IF COL_LENGTH(N'medilich.Visit', N'CreatedAtUtc') IS NULL
        ALTER TABLE medilich.Visit ADD CreatedAtUtc datetime2(0) NOT NULL CONSTRAINT DF_Visit_Created DEFAULT (SYSUTCDATETIME());
    IF COL_LENGTH(N'medilich.Visit', N'UpdatedAtUtc') IS NULL
        ALTER TABLE medilich.Visit ADD UpdatedAtUtc datetime2(0) NOT NULL CONSTRAINT DF_Visit_Updated DEFAULT (SYSUTCDATETIME());

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'medilich.Visit') AND name = N'IX_Visit_BookingCode')
        CREATE INDEX IX_Visit_BookingCode ON medilich.Visit(BookingCode);

    COMMIT TRANSACTION;
    PRINT N'Đã nâng cấp lược đồ medilich thành công.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
