using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EquityHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261219231120_PortfolioTargets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PortfolioTargets",
            columns: table => new
            {
                PortfolioId = table.Column<long>(type: "INTEGER", nullable: false),
                Symbol = table.Column<string>(type: "TEXT", nullable: false),
                TargetPercent = table.Column<decimal>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PortfolioTargets", x => new { x.PortfolioId, x.Symbol });
                table.ForeignKey(
                    name: "FK_PortfolioTargets_Portfolios_PortfolioId",
                    column: x => x.PortfolioId,
                    principalTable: "Portfolios",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PortfolioTargets");
    }
}
