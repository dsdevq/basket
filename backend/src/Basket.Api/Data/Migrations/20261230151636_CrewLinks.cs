using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Basket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CrewLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "link_run_id",
                table: "store_listing",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "linked_by_basket_at",
                table: "store_listing",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "settled_by_run_id",
                table: "match_candidate",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "link_run_id",
                table: "store_listing");

            migrationBuilder.DropColumn(
                name: "linked_by_basket_at",
                table: "store_listing");

            migrationBuilder.DropColumn(
                name: "settled_by_run_id",
                table: "match_candidate");
        }
    }
}
