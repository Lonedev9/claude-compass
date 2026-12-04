using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PantryGo.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class BrandedQrImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LocationQrImages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RoomId = table.Column<int>(type: "INTEGER", nullable: true),
                    SeatId = table.Column<int>(type: "INTEGER", nullable: true),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: false),
                    Height = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: true),
                    DecodedText = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    LinkAtUpload = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    Verification = table.Column<int>(type: "INTEGER", nullable: false),
                    UploadedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UploadedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationQrImages", x => x.Id);
                    table.CheckConstraint("CK_LocationQrImage_OneLocation", "(RoomId IS NOT NULL AND SeatId IS NULL) OR (RoomId IS NULL AND SeatId IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_LocationQrImages_Rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "Rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LocationQrImages_Seats_SeatId",
                        column: x => x.SeatId,
                        principalTable: "Seats",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocationQrImages_RoomId",
                table: "LocationQrImages",
                column: "RoomId",
                unique: true,
                filter: "RoomId IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LocationQrImages_SeatId",
                table: "LocationQrImages",
                column: "SeatId",
                unique: true,
                filter: "SeatId IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LocationQrImages");
        }
    }
}
