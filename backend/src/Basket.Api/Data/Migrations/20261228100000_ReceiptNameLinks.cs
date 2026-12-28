using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Basket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptNameLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_link_run",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    products_created = table.Column<int>(type: "integer", nullable: false),
                    lines_linked = table.Column<int>(type: "integer", nullable: false),
                    undone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_link_run", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "receipt_linked_line",
                columns: table => new
                {
                    trip_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_linked_line", x => x.trip_item_id);
                    table.ForeignKey(
                        name: "FK_receipt_linked_line_product_product_id",
                        column: x => x.product_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_receipt_linked_line_receipt_link_run_run_id",
                        column: x => x.run_id,
                        principalTable: "receipt_link_run",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_receipt_linked_line_trip_item_trip_item_id",
                        column: x => x.trip_item_id,
                        principalTable: "trip_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "receipt_linked_product",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_linked_product", x => x.product_id);
                    table.ForeignKey(
                        name: "FK_receipt_linked_product_product_product_id",
                        column: x => x.product_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_receipt_linked_product_receipt_link_run_run_id",
                        column: x => x.run_id,
                        principalTable: "receipt_link_run",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_linked_line_product_id",
                table: "receipt_linked_line",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_linked_line_run_id",
                table: "receipt_linked_line",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_linked_product_run_id",
                table: "receipt_linked_product",
                column: "run_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_linked_line");

            migrationBuilder.DropTable(
                name: "receipt_linked_product");

            migrationBuilder.DropTable(
                name: "receipt_link_run");
        }
    }
}
