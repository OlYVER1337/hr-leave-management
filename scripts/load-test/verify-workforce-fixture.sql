SET NOCOUNT ON;

DECLARE @Employees int =
(
    SELECT COUNT(*)
    FROM HR_DB.dbo.Employees
    WHERE Email LIKE N'loadtest.user.%@example.invalid'
      AND IsActive = 1
);

DECLARE @Requests int =
(
    SELECT COUNT(*)
    FROM Leave_DB.dbo.LeaveRequests
    WHERE Reason LIKE N'LOADTEST:%'
      AND EmployeeId IN
      (
          SELECT Id
          FROM HR_DB.dbo.Employees
          WHERE Email LIKE N'loadtest.user.%@example.invalid'
      )
);

DECLARE @Managers int =
(
    SELECT COUNT(*)
    FROM HR_DB.dbo.Employees
    WHERE Code LIKE N'LTM%'
      AND Role = N'Manager'
      AND IsActive = 1
);

SELECT CONCAT(
    'WORKFORCE_FIXTURE|',
    @Employees,
    '|',
    @Requests,
    '|',
    @Managers
);
