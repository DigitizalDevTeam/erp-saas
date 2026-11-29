using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErpPos.Platform.Migrations.Schema
{
    /// <inheritdoc />
    public partial class TableLayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "height",
                table: "pos_table",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "pos_x",
                table: "pos_table",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pos_y",
                table: "pos_table",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "shape",
                table: "pos_table",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "width",
                table: "pos_table",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "height",
                table: "pos_table");

            migrationBuilder.DropColumn(
                name: "pos_x",
                table: "pos_table");

            migrationBuilder.DropColumn(
                name: "pos_y",
                table: "pos_table");

            migrationBuilder.DropColumn(
                name: "shape",
                table: "pos_table");

            migrationBuilder.DropColumn(
                name: "width",
                table: "pos_table");
        }
    }
}
