using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BillsApi.Migrations
{
    /// <inheritdoc />
    public partial class AddBillShareInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillShareInvitations",
                columns: table => new
                {
                    Id = table.Column<string>(maxLength: 450, nullable: false),
                    BillId = table.Column<int>(nullable: false),
                    FromUserId = table.Column<string>(maxLength: 450, nullable: false),
                    ToUserId = table.Column<string>(maxLength: 450, nullable: false),
                    ToEmail = table.Column<string>(maxLength: 256, nullable: false),
                    TokenHash = table.Column<string>(maxLength: 128, nullable: false),
                    CreatedAt = table.Column<DateTime>(nullable: false),
                    ExpiresAt = table.Column<DateTime>(nullable: false),
                    Accepted = table.Column<bool>(nullable: false, defaultValue: false),
                    Declined = table.Column<bool>(nullable: false, defaultValue: false),
                    RespondedAt = table.Column<DateTime>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillShareInvitations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillShareInvitations_Bills_BillId",
                        column: x => x.BillId,
                        principalTable: "Bills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BillShareInvitations_Users_FromUserId",
                        column: x => x.FromUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BillShareInvitations_Users_ToUserId",
                        column: x => x.ToUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillShareInvitations_BillId_ToUserId_Accepted_Declined",
                table: "BillShareInvitations",
                columns: new[] { "BillId", "ToUserId", "Accepted", "Declined" });

            migrationBuilder.CreateIndex(
                name: "IX_BillShareInvitations_FromUserId",
                table: "BillShareInvitations",
                column: "FromUserId");

            migrationBuilder.CreateIndex(
                name: "IX_BillShareInvitations_TokenHash",
                table: "BillShareInvitations",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillShareInvitations_ToUserId",
                table: "BillShareInvitations",
                column: "ToUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillShareInvitations");
        }
    }
}
