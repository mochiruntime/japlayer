using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Japlayer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaLocationVrProperties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "vrEyeSelection",
                table: "MediaLocations",
                type: "INT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "vrProjectionType",
                table: "MediaLocations",
                type: "INT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "vrStereoLayout",
                table: "MediaLocations",
                type: "INT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "vrEyeSelection",
                table: "MediaLocations");

            migrationBuilder.DropColumn(
                name: "vrProjectionType",
                table: "MediaLocations");

            migrationBuilder.DropColumn(
                name: "vrStereoLayout",
                table: "MediaLocations");
        }
    }
}
