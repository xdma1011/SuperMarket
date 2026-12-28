using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SupermarketSystem.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderDeliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DriverId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DriverName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ChangeFloat = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    GoodsTotal = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    CouponDiscount = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    CatalogVersion = table.Column<long>(type: "bigint", nullable: false),
                    AppliedPromotions = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    DispatchedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DispatchedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ReportedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReportedPaymentMethodId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExpectedCash = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    ReceivedCash = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    RepaidAmount = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    ClientRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDeliveries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrderDeliveries_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveries_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveries_Users_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveries_Users_DispatchedByUserId",
                        column: x => x.DispatchedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDeliveries_Users_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_BranchId_ClosedAtUtc",
                table: "OrderDeliveries",
                columns: new[] { "BranchId", "ClosedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_BranchId_Status_DispatchedAtUtc",
                table: "OrderDeliveries",
                columns: new[] { "BranchId", "Status", "DispatchedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_ClientRequestId",
                table: "OrderDeliveries",
                column: "ClientRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_ClosedByUserId",
                table: "OrderDeliveries",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_DispatchedByUserId",
                table: "OrderDeliveries",
                column: "DispatchedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_DriverId",
                table: "OrderDeliveries",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDeliveries_OrderId",
                table: "OrderDeliveries",
                column: "OrderId",
                unique: true,
                filter: "[Status] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderDeliveries");
        }
    }
}
