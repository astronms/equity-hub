using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EquityHub.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261219181855_InitialImport : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Portfolios",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                BaseCurrency = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Portfolios", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Accounts",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Broker = table.Column<string>(type: "TEXT", nullable: false),
                Number = table.Column<string>(type: "TEXT", nullable: false),
                Product = table.Column<string>(type: "TEXT", nullable: false),
                Currency = table.Column<int>(type: "INTEGER", nullable: false),
                PortfolioId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Accounts", x => x.Id);
                table.ForeignKey(
                    name: "FK_Accounts_Portfolios_PortfolioId",
                    column: x => x.PortfolioId,
                    principalTable: "Portfolios",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Batches",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AccountId = table.Column<long>(type: "INTEGER", nullable: true),
                FileName = table.Column<string>(type: "TEXT", nullable: false),
                FileHash = table.Column<string>(type: "TEXT", nullable: false),
                ImportedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                AsOf = table.Column<DateTime>(type: "TEXT", nullable: true),
                Status = table.Column<string>(type: "TEXT", nullable: false),
                Added = table.Column<int>(type: "INTEGER", nullable: false),
                Duplicates = table.Column<int>(type: "INTEGER", nullable: false),
                Issues = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Batches", x => x.Id);
                table.ForeignKey(
                    name: "FK_Batches_Accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "Accounts",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "CashOperations",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ExternalId = table.Column<string>(type: "TEXT", nullable: false),
                Time = table.Column<DateTime>(type: "TEXT", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                Symbol = table.Column<string>(type: "TEXT", nullable: true),
                PositionId = table.Column<string>(type: "TEXT", nullable: true),
                OriginalType = table.Column<string>(type: "TEXT", nullable: false),
                Comment = table.Column<string>(type: "TEXT", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Currency = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CashOperations", x => x.Id);
                table.ForeignKey(
                    name: "FK_CashOperations_Accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "Accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CashOperations_Batches_BatchId",
                    column: x => x.BatchId,
                    principalTable: "Batches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ClosedPositions",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ClosedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                ClosePrice = table.Column<decimal>(type: "TEXT", nullable: false),
                Commission = table.Column<decimal>(type: "TEXT", nullable: true),
                Part = table.Column<int>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Currency = table.Column<int>(type: "INTEGER", nullable: false),
                PositionId = table.Column<string>(type: "TEXT", nullable: false),
                Symbol = table.Column<string>(type: "TEXT", nullable: false),
                Side = table.Column<int>(type: "INTEGER", nullable: false),
                Quantity = table.Column<decimal>(type: "TEXT", nullable: false),
                OpenedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                OpenPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                GrossProfit = table.Column<decimal>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClosedPositions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClosedPositions_Accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "Accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ClosedPositions_Batches_BatchId",
                    column: x => x.BatchId,
                    principalTable: "Batches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OpenPositions",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AsOf = table.Column<DateTime>(type: "TEXT", nullable: false),
                MarketPrice = table.Column<decimal>(type: "TEXT", nullable: true),
                MarketValue = table.Column<decimal>(type: "TEXT", nullable: true),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Currency = table.Column<int>(type: "INTEGER", nullable: false),
                PositionId = table.Column<string>(type: "TEXT", nullable: false),
                Symbol = table.Column<string>(type: "TEXT", nullable: false),
                Side = table.Column<int>(type: "INTEGER", nullable: false),
                Quantity = table.Column<decimal>(type: "TEXT", nullable: false),
                OpenedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                OpenPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                GrossProfit = table.Column<decimal>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OpenPositions", x => x.Id);
                table.ForeignKey(
                    name: "FK_OpenPositions_Accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "Accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_OpenPositions_Batches_BatchId",
                    column: x => x.BatchId,
                    principalTable: "Batches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Transfers",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                OutgoingId = table.Column<long>(type: "INTEGER", nullable: false),
                IncomingId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Transfers", x => x.Id);
                table.ForeignKey(
                    name: "FK_Transfers_CashOperations_IncomingId",
                    column: x => x.IncomingId,
                    principalTable: "CashOperations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Transfers_CashOperations_OutgoingId",
                    column: x => x.OutgoingId,
                    principalTable: "CashOperations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Accounts_Broker_Number",
            table: "Accounts",
            columns: new[] { "Broker", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Accounts_PortfolioId",
            table: "Accounts",
            column: "PortfolioId");

        migrationBuilder.CreateIndex(
            name: "IX_Batches_AccountId_FileHash_AsOf_Status",
            table: "Batches",
            columns: new[] { "AccountId", "FileHash", "AsOf", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_CashOperations_AccountId_ExternalId",
            table: "CashOperations",
            columns: new[] { "AccountId", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CashOperations_AccountId_PositionId",
            table: "CashOperations",
            columns: new[] { "AccountId", "PositionId" });

        migrationBuilder.CreateIndex(
            name: "IX_CashOperations_BatchId",
            table: "CashOperations",
            column: "BatchId");

        migrationBuilder.CreateIndex(
            name: "IX_CashOperations_Kind_Time",
            table: "CashOperations",
            columns: new[] { "Kind", "Time" });

        migrationBuilder.CreateIndex(
            name: "IX_ClosedPositions_AccountId_PositionId_ClosedAt_Part",
            table: "ClosedPositions",
            columns: new[] { "AccountId", "PositionId", "ClosedAt", "Part" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ClosedPositions_BatchId",
            table: "ClosedPositions",
            column: "BatchId");

        migrationBuilder.CreateIndex(
            name: "IX_OpenPositions_AccountId_AsOf_PositionId",
            table: "OpenPositions",
            columns: new[] { "AccountId", "AsOf", "PositionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OpenPositions_BatchId",
            table: "OpenPositions",
            column: "BatchId");

        migrationBuilder.CreateIndex(
            name: "IX_Portfolios_Name",
            table: "Portfolios",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Transfers_IncomingId",
            table: "Transfers",
            column: "IncomingId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Transfers_OutgoingId",
            table: "Transfers",
            column: "OutgoingId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ClosedPositions");

        migrationBuilder.DropTable(
            name: "OpenPositions");

        migrationBuilder.DropTable(
            name: "Transfers");

        migrationBuilder.DropTable(
            name: "CashOperations");

        migrationBuilder.DropTable(
            name: "Batches");

        migrationBuilder.DropTable(
            name: "Accounts");

        migrationBuilder.DropTable(
            name: "Portfolios");
    }
}
