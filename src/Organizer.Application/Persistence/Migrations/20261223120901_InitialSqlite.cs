using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Organizer.Application.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSqlite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PhotoFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    FileExtension = table.Column<string>(type: "TEXT", maxLength: 15, nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "BINARY"),
                    FileSize = table.Column<long>(type: "INTEGER", nullable: true),
                    FileDescription = table.Column<string>(type: "TEXT", nullable: true),
                    PhotoTaken = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FileCreated = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Hash = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Longitude = table.Column<double>(type: "REAL", nullable: true),
                    Latitude = table.Column<double>(type: "REAL", nullable: true),
                    Location = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhotoFiles", x => x.Id);
                    table.UniqueConstraint("AK_PhotoFiles_FilePath", x => x.FilePath);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PhotoFiles_Hash",
                table: "PhotoFiles",
                column: "Hash");

            migrationBuilder.CreateIndex(
                name: "IX_PhotoFiles_Location",
                table: "PhotoFiles",
                column: "Location");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PhotoFiles");
        }
    }
}
