using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetSim.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectNetworks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectNetworks",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    NetworkJson = table.Column<string>(type: "jsonb", nullable: false),
                    FormatVersion = table.Column<int>(type: "integer", nullable: false),
                    SavedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectNetworks", x => x.ProjectId);
                    table.ForeignKey(
                        name: "FK_ProjectNetworks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectNetworks");
        }
    }
}
