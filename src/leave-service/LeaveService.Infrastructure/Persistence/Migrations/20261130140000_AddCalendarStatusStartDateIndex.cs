using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeaveService.Infrastructure.Persistence.Migrations;

public partial class AddCalendarStatusStartDateIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_LeaveRequests_Status_StartDate",
            table: "LeaveRequests",
            columns: new[] { "Status", "StartDate" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LeaveRequests_Status_StartDate",
            table: "LeaveRequests");
    }
}
