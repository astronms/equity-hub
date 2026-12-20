using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EquityHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261219184344_PortfolioHistory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Instruments",
            columns: table => new
            {
                Broker = table.Column<string>(type: "TEXT", nullable: false),
                Symbol = table.Column<string>(type: "TEXT", nullable: false),
                AssetClass = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Instruments", x => new { x.Broker, x.Symbol });
            });

        migrationBuilder.CreateTable(
            name: "PortfolioSnapshots",
            columns: table => new
            {
                Scope = table.Column<string>(type: "TEXT", nullable: false),
                Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                CashPln = table.Column<decimal>(type: "TEXT", nullable: false),
                MarketPln = table.Column<decimal>(type: "TEXT", nullable: true),
                ExternalFlowPln = table.Column<decimal>(type: "TEXT", nullable: false),
                NetContributionsPln = table.Column<decimal>(type: "TEXT", nullable: false),
                CumulativeTwr = table.Column<decimal>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PortfolioSnapshots", x => new { x.Scope, x.Date });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Instruments");

        migrationBuilder.DropTable(
            name: "PortfolioSnapshots");
    }
}
