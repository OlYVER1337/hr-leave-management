using HrService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(HrDbContext))]
public sealed partial class AllowLeaveCancelAgentActions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_PendingAgentActions_ActionType",
            table: "PendingAgentActions");

        migrationBuilder.AddCheckConstraint(
            name: "CK_PendingAgentActions_ActionType",
            table: "PendingAgentActions",
            sql: "[ActionType] IN (N'LEAVE_CREATE', N'LEAVE_CANCEL')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_PendingAgentActions_ActionType",
            table: "PendingAgentActions");

        migrationBuilder.AddCheckConstraint(
            name: "CK_PendingAgentActions_ActionType",
            table: "PendingAgentActions",
            sql: "[ActionType] = N'LEAVE_CREATE'");
    }
}
