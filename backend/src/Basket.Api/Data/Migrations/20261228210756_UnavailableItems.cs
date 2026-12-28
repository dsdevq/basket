using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Basket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class UnavailableItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "unavailable_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    trip_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    store = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    marked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    marked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    list_item_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unavailable_item", x => x.id);
                    table.ForeignKey(
                        name: "FK_unavailable_item_list_item_list_item_id",
                        column: x => x.list_item_id,
                        principalTable: "list_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_unavailable_item_product_product_id",
                        column: x => x.product_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_unavailable_item_trip_trip_id",
                        column: x => x.trip_id,
                        principalTable: "trip",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_unavailable_item_users_marked_by_user_id",
                        column: x => x.marked_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_unavailable_item_list_item_id",
                table: "unavailable_item",
                column: "list_item_id",
                unique: true,
                filter: "list_item_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_unavailable_item_marked_by_user_id",
                table: "unavailable_item",
                column: "marked_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_unavailable_item_product_id",
                table: "unavailable_item",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_unavailable_item_trip_id",
                table: "unavailable_item",
                column: "trip_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "unavailable_item");
        }
    }
}
