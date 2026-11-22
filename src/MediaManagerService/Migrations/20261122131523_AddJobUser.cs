using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaManagerService.Migrations
{
    /// <inheritdoc />
    public partial class AddJobUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "user_id",
                table: "jobs",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_UserId",
                table: "jobs",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_UserId",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "user_id",
                table: "jobs");
        }
    }
}
