using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SupermarketSystem.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class AddShelfCostAndDebtReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "SaleInvoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalRefundedAmount",
                table: "SaleInvoices",
                type: "numeric(18,4)",
                nullable: false,
                defaultValue: 0m);

            // المسترجع على الفواتير القديمة - بلاه ديونها بتطلع غلط.
            migrationBuilder.Sql(@"UPDATE ""SaleInvoices"" SET ""TotalRefundedAmount"" = (SELECT COALESCE(SUM(r.""TotalRefundedAmount""), 0) FROM ""ReturnInvoices"" r WHERE r.""OriginalSaleInvoiceId"" = ""SaleInvoices"".""Id"") WHERE ""TotalReturnedAmount"" > 0;");

            migrationBuilder.CreateTable(
                name: "ShelfCostEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AverageUnitCost = table.Column<decimal>(type: "numeric(18,6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShelfCostEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShelfCostEntries_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShelfCostEntries_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SaleInvoices_EmployeeId",
                table: "SaleInvoices",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ShelfCostEntries_BranchId",
                table: "ShelfCostEntries",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ShelfCostEntries_ProductId_BranchId_EffectiveAtUtc",
                table: "ShelfCostEntries",
                columns: new[] { "ProductId", "BranchId", "EffectiveAtUtc" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleInvoices_Employees_EmployeeId",
                table: "SaleInvoices",
                column: "EmployeeId",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleInvoices_Employees_EmployeeId",
                table: "SaleInvoices");

            migrationBuilder.DropTable(
                name: "ShelfCostEntries");

            migrationBuilder.DropIndex(
                name: "IX_SaleInvoices_EmployeeId",
                table: "SaleInvoices");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "SaleInvoices");

            migrationBuilder.DropColumn(
                name: "TotalRefundedAmount",
                table: "SaleInvoices");
        }
    }
}
