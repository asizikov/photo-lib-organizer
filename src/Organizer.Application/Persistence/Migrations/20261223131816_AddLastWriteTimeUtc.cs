using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Organizer.Application.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223131816_AddLastWriteTimeUtc : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "LastWriteTimeUtc",
            table: "PhotoFiles",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LastWriteTimeUtc",
            table: "PhotoFiles");
    }
}
