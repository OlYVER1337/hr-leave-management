SET NOCOUNT ON;
-- Bắt buộc: bảng UserRoles có unique index có điều kiện (filtered), cần QUOTED_IDENTIFIER ON.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @EmployeeCount int = TRY_CONVERT(int, '$(EmployeeCount)');
DECLARE @RequestsPerEmployee int = TRY_CONVERT(int, '$(RequestsPerEmployee)');
DECLARE @ManagerCount int = TRY_CONVERT(int, '$(ManagerCount)');
DECLARE @PendingPercent int = TRY_CONVERT(int, '$(PendingPercent)');

PRINT CONCAT(
    'Seed configuration: EmployeeCount=', @EmployeeCount,
    '; RequestsPerEmployee=', @RequestsPerEmployee,
    '; ManagerCount=', @ManagerCount,
    '; PendingPercent=', @PendingPercent, '.'
);

IF @EmployeeCount IS NULL OR @EmployeeCount NOT BETWEEN 1000 AND 5000
    THROW 51000, 'EmployeeCount must be between 1000 and 5000.', 1;
IF @RequestsPerEmployee IS NULL OR @RequestsPerEmployee NOT BETWEEN 1 AND 20
    THROW 51001, 'RequestsPerEmployee must be between 1 and 20.', 1;
IF @ManagerCount IS NULL OR @ManagerCount NOT BETWEEN 1 AND 200
    THROW 51005, 'ManagerCount must be between 1 and 200.', 1;
IF @PendingPercent IS NULL OR @PendingPercent NOT IN (25, 50)
    THROW 51008, 'PendingPercent must be 25 (standard seed) or 50 (approval sustained seed).', 1;
IF @PendingPercent = 50 AND @RequestsPerEmployee <> 20
    THROW 51010, 'PendingPercent=50 requires RequestsPerEmployee=20 to preserve the per-employee balance quota.', 1;

CREATE TABLE #LoadTestEmployees
(
    EmployeeId uniqueidentifier NOT NULL PRIMARY KEY,
    Code nvarchar(20) NOT NULL
);

-- Giữ toàn bộ namespace load-test để dọn fixture cũ khi giảm quy mô seed.
CREATE TABLE #AllLoadTestEmployees
(
    EmployeeId uniqueidentifier NOT NULL PRIMARY KEY
);

CREATE TABLE #ExtraLoadTestEmployees
(
    EmployeeId uniqueidentifier NOT NULL PRIMARY KEY
);

USE HR_DB;

DECLARE @ManagerId uniqueidentifier;
DECLARE @DepartmentId int;
DECLARE @PasswordHash nvarchar(max);

SELECT TOP (1)
    @ManagerId = Id,
    @DepartmentId = DepartmentId,
    @PasswordHash = PasswordHash
FROM dbo.Employees
WHERE Role = N'Manager' AND IsActive = 1
ORDER BY Code;

IF @ManagerId IS NULL
    THROW 51002, 'An active Manager is required before seeding load-test employees.', 1;

DECLARE @ManagerRoleId int = (SELECT Id FROM dbo.Roles WHERE Code = N'Manager' AND IsActive = 1);
DECLARE @EmployeeRoleId int = (SELECT Id FROM dbo.Roles WHERE Code = N'Employee' AND IsActive = 1);

IF @ManagerRoleId IS NULL OR @EmployeeRoleId IS NULL
    THROW 51006, 'The Manager and Employee roles must exist. Start hr-service once so authorization is seeded.', 1;

CREATE TABLE #LoadTestManagers
(
    ManagerId uniqueidentifier NOT NULL PRIMARY KEY,
    Number int NOT NULL
);

;WITH NumberSource AS
(
    SELECT CONVERT(int, ROW_NUMBER() OVER (ORDER BY (SELECT NULL))) AS Number
    FROM sys.all_objects AS firstSource
    CROSS JOIN sys.all_objects AS secondSource
),
ManagerNumbers AS
(
    SELECT Number
    FROM NumberSource
    WHERE Number <= @ManagerCount
)
INSERT INTO dbo.Employees
(
    Id, Code, FullName, Email, PasswordHash, Role, HireDate, IsActive,
    DepartmentId, ManagerId
)
SELECT
    NEWID(),
    N'LTM' + RIGHT(N'0000' + CONVERT(nvarchar(4), Number), 4),
    N'Load Test Manager ' + CONVERT(nvarchar(4), Number),
    N'loadtest.manager.' + RIGHT(N'0000' + CONVERT(nvarchar(4), Number), 4) + N'@example.invalid',
    @PasswordHash,
    N'Manager',
    DATEADD(day, -Number % 1800, CONVERT(date, SYSUTCDATETIME())),
    1,
    @DepartmentId,
    NULL
FROM ManagerNumbers
WHERE NOT EXISTS
(
    SELECT 1
    FROM dbo.Employees AS existing
    WHERE existing.Code = N'LTM' + RIGHT(N'0000' + CONVERT(nvarchar(4), Number), 4)
);

INSERT INTO #LoadTestManagers (ManagerId, Number)
SELECT Id, TRY_CONVERT(int, SUBSTRING(Code, 4, 4))
FROM dbo.Employees
WHERE Code LIKE N'LTM%' AND Role = N'Manager' AND IsActive = 1
  AND TRY_CONVERT(int, SUBSTRING(Code, 4, 4)) BETWEEN 1 AND @ManagerCount;

IF (SELECT COUNT(*) FROM #LoadTestManagers) <> @ManagerCount
    THROW 51007, 'The requested load-test manager set could not be prepared.', 1;

INSERT INTO dbo.UserRoles (EmployeeId, RoleId, GrantedByEmployeeId, GrantedAtUtc)
SELECT m.ManagerId, @ManagerRoleId, NULL, SYSUTCDATETIME()
FROM #LoadTestManagers AS m
WHERE NOT EXISTS
(
    SELECT 1
    FROM dbo.UserRoles AS ur
    WHERE ur.EmployeeId = m.ManagerId AND ur.RoleId = @ManagerRoleId AND ur.RevokedAtUtc IS NULL
);

INSERT INTO #LoadTestEmployees (EmployeeId, Code)
SELECT TOP (@EmployeeCount) Id, Code
FROM dbo.Employees
WHERE Email LIKE N'loadtest.user.%@example.invalid'
ORDER BY Code;

;WITH NumberSource AS
(
    SELECT CONVERT(int, ROW_NUMBER() OVER (ORDER BY (SELECT NULL))) AS Number
    FROM sys.all_objects AS firstSource
    CROSS JOIN sys.all_objects AS secondSource
),
Numbers AS
(
    SELECT Number
    FROM NumberSource
    WHERE Number <= @EmployeeCount
)
INSERT INTO dbo.Employees
(
    Id, Code, FullName, Email, PasswordHash, Role, HireDate, IsActive,
    DepartmentId, ManagerId
)
OUTPUT inserted.Id, inserted.Code INTO #LoadTestEmployees (EmployeeId, Code)
SELECT
    NEWID(),
    N'LT' + RIGHT(N'0000000' + CONVERT(nvarchar(7), Numbers.Number), 7),
    N'Load Test Employee ' + CONVERT(nvarchar(7), Numbers.Number),
    N'loadtest.user.' + RIGHT(N'0000000' + CONVERT(nvarchar(7), Numbers.Number), 7)
        + N'@example.invalid',
    @PasswordHash,
    N'Employee',
    DATEADD(day, -Numbers.Number % 1800, CONVERT(date, SYSUTCDATETIME())),
    1,
    @DepartmentId,
    NULL
FROM Numbers
WHERE NOT EXISTS
(
    SELECT 1
    FROM dbo.Employees AS existing
    WHERE existing.Code = N'LT' + RIGHT(N'0000000' + CONVERT(nvarchar(7), Numbers.Number), 7)
);

;WITH Assignment AS
(
    SELECT
        loadTest.EmployeeId,
        ((TRY_CONVERT(int, SUBSTRING(loadTest.Code, 3, 7)) - 1) % @ManagerCount) + 1 AS ManagerNumber
    FROM #LoadTestEmployees AS loadTest
)
UPDATE e
SET e.ManagerId = m.ManagerId
FROM dbo.Employees AS e
INNER JOIN Assignment AS a ON a.EmployeeId = e.Id
INNER JOIN #LoadTestManagers AS m ON m.Number = a.ManagerNumber;

IF (SELECT COUNT(*) FROM #LoadTestEmployees) <> @EmployeeCount
    THROW 51003, 'The requested load-test employee set could not be prepared.', 1;

-- Employees are inserted after AuthorizationSeeder runs at HR startup.
-- Assign the least-privilege Employee role here, including existing fixture
-- accounts that have no active RBAC assignment. Preserve any active manual grant.
INSERT INTO dbo.UserRoles (EmployeeId, RoleId, GrantedByEmployeeId, GrantedAtUtc)
SELECT employee.EmployeeId, @EmployeeRoleId, NULL, SYSUTCDATETIME()
FROM #LoadTestEmployees AS employee
WHERE NOT EXISTS
(
    SELECT 1
    FROM dbo.UserRoles AS existingRole
    WHERE existingRole.EmployeeId = employee.EmployeeId
      AND existingRole.RevokedAtUtc IS NULL
);

INSERT INTO #AllLoadTestEmployees (EmployeeId)
SELECT Id
FROM HR_DB.dbo.Employees
WHERE Email LIKE N'loadtest.user.%@example.invalid';

INSERT INTO #ExtraLoadTestEmployees (EmployeeId)
SELECT allEmployees.EmployeeId
FROM #AllLoadTestEmployees AS allEmployees
WHERE NOT EXISTS
(
    SELECT 1
    FROM #LoadTestEmployees AS targetEmployees
    WHERE targetEmployees.EmployeeId = allEmployees.EmployeeId
);

USE Leave_DB;

DECLARE @LeaveTypeId int;
DECLARE @RequestCount int = @EmployeeCount * @RequestsPerEmployee;
DECLARE @Year int = YEAR(SYSUTCDATETIME());
DECLARE @YearStart date = DATEFROMPARTS(@Year, 1, 1);
DECLARE @YearEnd date = DATEADD(day, -1, DATEFROMPARTS(@Year + 1, 1, 1));

SELECT @LeaveTypeId = Id
FROM HR_DB.dbo.LeaveTypes
WHERE Code = N'ANNUAL' AND IsActive = 1;

IF @LeaveTypeId IS NULL
    THROW 51004, 'An active ANNUAL leave type is required before seeding requests.', 1;

-- Chỉ reseed khi toàn bộ namespace load-test không có request ngoài fixture.
-- Dừng trước mọi thao tác xóa để không làm mất dữ liệu được tạo thủ công trên stack test.
IF EXISTS
(
    SELECT 1
    FROM dbo.LeaveRequests AS request
    INNER JOIN #AllLoadTestEmployees AS loadTest
        ON loadTest.EmployeeId = request.EmployeeId
    WHERE request.Reason NOT LIKE N'LOADTEST:%'
)
    THROW 51013, 'Load-test employees still own non-LOADTEST leave requests; review them before reseeding.', 1;

CREATE TABLE #LoadTestRequests
(
    RequestId uniqueidentifier NOT NULL PRIMARY KEY,
    EmployeeId uniqueidentifier NOT NULL,
    ApproverId uniqueidentifier NULL,
    DepartmentId int NOT NULL,
    StartDate date NOT NULL,
    EndDate date NOT NULL,
    TotalDays decimal(6,1) NOT NULL,
    Status nvarchar(20) NOT NULL,
    CreatedAtUtc datetime2 NOT NULL,
    RequestNumber int NOT NULL
);

BEGIN TRANSACTION;

DELETE request
FROM dbo.LeaveRequests AS request
INNER JOIN #AllLoadTestEmployees AS employee ON employee.EmployeeId = request.EmployeeId
WHERE request.Reason LIKE N'LOADTEST:%';

DELETE balance
FROM dbo.LeaveBalances AS balance
INNER JOIN #AllLoadTestEmployees AS employee ON employee.EmployeeId = balance.EmployeeId;

-- Materialize calendar trước khi lọc để SQL Server không đẩy DATEADD
-- lên toàn bộ Cartesian row source của sys.all_objects và đánh giá ngày ngoài năm.
CREATE TABLE #CalendarDays
(
    CalendarDate date NOT NULL PRIMARY KEY
);

;WITH CalendarDays AS
(
    SELECT @YearStart AS CalendarDate
    UNION ALL
    SELECT DATEADD(day, 1, CalendarDate)
    FROM CalendarDays
    WHERE CalendarDate < @YearEnd
)
INSERT INTO #CalendarDays (CalendarDate)
SELECT CalendarDate
FROM CalendarDays
OPTION (MAXRECURSION 366);

CREATE TABLE #BusinessDays
(
    BusinessDayNumber int NOT NULL PRIMARY KEY,
    CalendarDate date NOT NULL UNIQUE
);

;WITH RankedBusinessDays AS
(
    -- Ngày làm việc: thứ Hai đến thứ Sáu, loại các ngày lễ đã cấu hình HR.
    SELECT
        CalendarDate,
        CONVERT(int, ROW_NUMBER() OVER (ORDER BY CalendarDate)) AS BusinessDayNumber
    FROM #CalendarDays AS calendar
    WHERE DATEDIFF(day, CONVERT(date, '19000101'), calendar.CalendarDate) % 7 BETWEEN 0 AND 4
      AND NOT EXISTS
      (
          SELECT 1
          FROM HR_DB.dbo.Holidays AS holiday
          WHERE holiday.HolidayDate = calendar.CalendarDate
      )
)
INSERT INTO #BusinessDays (BusinessDayNumber, CalendarDate)
SELECT BusinessDayNumber, CalendarDate
FROM RankedBusinessDays;

CREATE TABLE #ScheduleDates
(
    RequestSlot int NOT NULL PRIMARY KEY,
    CalendarDate date NOT NULL UNIQUE
);

;WITH RankedScheduleDates AS
(
    -- Chọn một ngày sau mỗi 5 ngày làm việc để các request không chồng lấn.
    SELECT
        CalendarDate,
        CONVERT(int, ROW_NUMBER() OVER (ORDER BY BusinessDayNumber)) AS RequestSlot
    FROM #BusinessDays
    WHERE (BusinessDayNumber - 1) % 5 = 0
)
INSERT INTO #ScheduleDates (RequestSlot, CalendarDate)
SELECT RequestSlot, CalendarDate
FROM RankedScheduleDates;

CREATE TABLE #EmployeeScheduleDates
(
    EmployeeNumber int NOT NULL,
    RequestSlot int NOT NULL,
    CalendarDate date NOT NULL,
    PRIMARY KEY (EmployeeNumber, RequestSlot)
);

IF @PendingPercent = 25
BEGIN
    -- Workforce: phân bổ đều trên cả năm thay vì đặt mọi nhân viên vào cùng các tuần đầu.
    -- Các đơn của cùng nhân viên cách nhau khoảng một phần năm số ngày làm việc,
    -- giữ không chồng lấn và tạo số sự kiện Calendar gần với fixture v4.
    DECLARE @SpreadWindow int =
        (SELECT COUNT(*) / @RequestsPerEmployee FROM #BusinessDays);

    IF @SpreadWindow < 1
        THROW 51014, 'Not enough business days to spread the Workforce fixture.', 1;

    INSERT INTO #EmployeeScheduleDates (EmployeeNumber, RequestSlot, CalendarDate)
    SELECT
        employeeNumber.EmployeeNumber,
        requestSlot.RequestSlot,
        businessDay.CalendarDate
    FROM #LoadTestEmployees AS loadTest
    CROSS APPLY
    (
        SELECT TRY_CONVERT(int, SUBSTRING(loadTest.Code, 3, 7)) AS EmployeeNumber
    ) AS employeeNumber
    CROSS JOIN #ScheduleDates AS requestSlot
    INNER JOIN #BusinessDays AS businessDay
        ON businessDay.BusinessDayNumber =
            ((employeeNumber.EmployeeNumber - 1) % @SpreadWindow) + 1 +
            ((requestSlot.RequestSlot - 1) * @SpreadWindow)
    WHERE requestSlot.RequestSlot <= @RequestsPerEmployee;
END
ELSE
BEGIN
    -- Approval sustained: các đơn của mỗi nhân viên cách nhau 5 ngày làm việc.
    INSERT INTO #EmployeeScheduleDates (EmployeeNumber, RequestSlot, CalendarDate)
    SELECT
        employeeNumber.EmployeeNumber,
        requestSlot.RequestSlot,
        requestSlot.CalendarDate
    FROM #LoadTestEmployees AS loadTest
    CROSS APPLY
    (
        SELECT TRY_CONVERT(int, SUBSTRING(loadTest.Code, 3, 7)) AS EmployeeNumber
    ) AS employeeNumber
    CROSS JOIN #ScheduleDates AS requestSlot
    WHERE requestSlot.RequestSlot <= @RequestsPerEmployee;
END;

;WITH EmployeeNumbers AS
(
    SELECT
        EmployeeId,
        Code,
        TRY_CONVERT(int, SUBSTRING(Code, 3, 7)) AS EmployeeNumber
    FROM #LoadTestEmployees
),
RequestNumberSource AS
(
    SELECT CONVERT(int, ROW_NUMBER() OVER (ORDER BY (SELECT NULL))) AS Number
    FROM sys.all_objects AS firstSource
    CROSS JOIN sys.all_objects AS secondSource
),
RequestNumbers AS
(
    SELECT Number
    FROM RequestNumberSource
    WHERE Number <= @RequestCount
)
INSERT INTO #LoadTestRequests
(
    RequestId, EmployeeId, ApproverId, DepartmentId, StartDate, EndDate,
    TotalDays, Status, CreatedAtUtc, RequestNumber
)
SELECT
    NEWID(),
    employee.EmployeeId,
    NULL,
    @DepartmentId,
    schedule.CalendarDate,
    schedule.CalendarDate,
    CONVERT(decimal(6,1), 1.0),
    CASE
        -- Seed tiêu chuẩn giữ phân phối 25% Pending như trước.
        WHEN @PendingPercent = 25 THEN
            CASE numbers.Number % 4
                WHEN 0 THEN N'Pending'
                WHEN 1 THEN N'Approved'
                WHEN 2 THEN N'Rejected'
                ELSE N'Cancelled'
            END
        -- Seed sustained: mỗi nhân viên có 20 request:
        -- 10 Pending, 2 Approved, 4 Rejected, 4 Cancelled.
        -- Used + Pending = 2 + 10 = 12 ngày, không vượt PolicyDays=12.
        WHEN ((numbers.Number - 1) % @RequestsPerEmployee) % 10 < 5 THEN N'Pending'
        WHEN ((numbers.Number - 1) % @RequestsPerEmployee) % 10 = 5 THEN N'Approved'
        WHEN ((numbers.Number - 1) % @RequestsPerEmployee) % 10 IN (6, 7) THEN N'Rejected'
        ELSE N'Cancelled'
    END,
    DATEADD(minute, -numbers.Number, SYSUTCDATETIME()),
    numbers.Number
FROM RequestNumbers AS numbers
INNER JOIN EmployeeNumbers AS employee
    ON employee.EmployeeNumber =
        ((numbers.Number - 1) / @RequestsPerEmployee) % @EmployeeCount + 1
INNER JOIN #EmployeeScheduleDates AS schedule
    ON schedule.EmployeeNumber = employee.EmployeeNumber
   AND schedule.RequestSlot = ((numbers.Number - 1) % @RequestsPerEmployee) + 1;

IF (SELECT COUNT(*) FROM #LoadTestRequests) <> @RequestCount
    THROW 51012, 'Could not allocate enough unique non-holiday business dates for the load-test requests.', 1;

IF EXISTS
(
    SELECT 1
    FROM
    (
        SELECT
            EmployeeId,
            StartDate,
            LAG(EndDate) OVER
                (PARTITION BY EmployeeId ORDER BY StartDate, RequestNumber) AS PreviousEndDate
        FROM #LoadTestRequests
    ) AS orderedRequests
    WHERE orderedRequests.PreviousEndDate >= orderedRequests.StartDate
)
    THROW 51009, 'Generated load-test requests overlap for the same employee.', 1;

IF EXISTS
(
    SELECT EmployeeId
    FROM #LoadTestRequests
    GROUP BY EmployeeId
    HAVING SUM
    (
        CASE WHEN Status IN (N'Pending', N'Approved') THEN TotalDays ELSE 0 END
    ) > 12.0
)
    THROW 51011, 'Generated load-test Used + Pending days exceed the seeded PolicyDays quota.', 1;

UPDATE request
SET request.ApproverId = employee.ManagerId
FROM #LoadTestRequests AS request
INNER JOIN HR_DB.dbo.Employees AS employee ON employee.Id = request.EmployeeId;

INSERT INTO dbo.LeaveRequests
(
    Id, EmployeeId, ApproverId, DepartmentId, LeaveTypeId, StartDate, EndDate,
    TotalDays, Reason, Status, CreatedAtUtc, DecidedAtUtc
)
SELECT
    RequestId,
    EmployeeId,
    ApproverId,
    DepartmentId,
    @LeaveTypeId,
    StartDate,
    EndDate,
    TotalDays,
    N'LOADTEST:' + CONVERT(nvarchar(10), RequestNumber),
    Status,
    CreatedAtUtc,
    CASE WHEN Status = N'Pending' THEN NULL ELSE DATEADD(hour, 1, CreatedAtUtc) END
FROM #LoadTestRequests;

INSERT INTO dbo.LeaveRequestYearAllocations (LeaveRequestId, Year, Days)
SELECT RequestId, @Year, TotalDays
FROM #LoadTestRequests;

INSERT INTO dbo.LeaveRequestHistories
(
    Id, LeaveRequestId, ActorId, Action, FromStatus, ToStatus, Note, CreatedAtUtc
)
SELECT
    NEWID(),
    RequestId,
    EmployeeId,
    N'Created',
    NULL,
    Status,
    N'Scale-test fixture',
    CreatedAtUtc
FROM #LoadTestRequests;

INSERT INTO dbo.LeaveBalances (Id, EmployeeId, LeaveTypeId, Year, PolicyDays, Used, Pending)
SELECT
    NEWID(),
    employee.EmployeeId,
    @LeaveTypeId,
    @Year,
    12.0,
    COALESCE(SUM(CASE WHEN request.Status = N'Approved' THEN request.TotalDays ELSE 0 END), 0),
    COALESCE(SUM(CASE WHEN request.Status = N'Pending' THEN request.TotalDays ELSE 0 END), 0)
FROM #LoadTestEmployees AS employee
LEFT JOIN #LoadTestRequests AS request ON request.EmployeeId = employee.EmployeeId
GROUP BY employee.EmployeeId;

COMMIT TRANSACTION;

-- Xóa phần nhân viên load-test dư khi seed giảm từ 5.000 về 1.000.
-- Các request/balance của toàn bộ namespace đã được dọn trong Leave_DB phía trên.
USE HR_DB;

DELETE FROM dbo.AuthzAuditLog
WHERE ActorEmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees)
   OR TargetEmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

UPDATE dbo.UserRoles
SET GrantedByEmployeeId = NULL
WHERE GrantedByEmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

UPDATE dbo.UserRoles
SET RevokedByEmployeeId = NULL
WHERE RevokedByEmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

DELETE FROM dbo.UserRoles
WHERE EmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

DELETE FROM dbo.RefreshTokens
WHERE EmployeeId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

UPDATE dbo.Employees
SET ManagerId = NULL
WHERE ManagerId IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

DELETE FROM dbo.Employees
WHERE Id IN (SELECT EmployeeId FROM #ExtraLoadTestEmployees);

SELECT
    @EmployeeCount AS SeededEmployees,
    @RequestCount AS SeededLeaveRequests,
    @Year AS LeaveYear;
