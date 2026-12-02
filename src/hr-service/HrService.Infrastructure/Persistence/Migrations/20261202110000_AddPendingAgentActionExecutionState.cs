using HrService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(HrDbContext))]
[Migration("20261202110000_AddPendingAgentActionExecutionState")]
public sealed class AddPendingAgentActionExecutionState : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ExecutionStartedAtUtc",
            table: "PendingAgentActions",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "LeaveRequestId",
            table: "PendingAgentActions",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ExecutionStartedAtUtc",
            table: "PendingAgentActions");

        migrationBuilder.DropColumn(
            name: "LeaveRequestId",
            table: "PendingAgentActions");
    }
}
