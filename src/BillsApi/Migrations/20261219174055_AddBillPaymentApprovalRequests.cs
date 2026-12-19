using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BillsApi.Migrations
{
    /// <inheritdoc />
    public partial class AddBillPaymentApprovalRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillPaymentApprovalRequests",
                columns: table => new
                {
                    Id = table.Column<string>(maxLength: 450, nullable: false),
                    BillId = table.Column<int>(nullable: false),
                    OwnerUserId = table.Column<string>(maxLength: 450, nullable: false),
                    RequesterUserId = table.Column<string>(maxLength: 450, nullable: false),
                    RequestedAt = table.Column<DateTime>(nullable: false),
                    Approved = table.Column<bool>(nullable: false, defaultValue: false),
                    Rejected = table.Column<bool>(nullable: false, defaultValue: false),
                    RespondedAt = table.Column<DateTime>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillPaymentApprovalRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillPaymentApprovalRequests_Bills_BillId",
                        column: x => x.BillId,
                        principalTable: "Bills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BillPaymentApprovalRequests_Users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BillPaymentApprovalRequests_Users_RequesterUserId",
                        column: x => x.RequesterUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillPaymentApprovalRequests_BillId_RequesterUserId_Approved_Rejected",
                table: "BillPaymentApprovalRequests",
                columns: new[] { "BillId", "RequesterUserId", "Approved", "Rejected" });

            migrationBuilder.CreateIndex(
                name: "IX_BillPaymentApprovalRequests_OwnerUserId",
                table: "BillPaymentApprovalRequests",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_BillPaymentApprovalRequests_RequesterUserId",
                table: "BillPaymentApprovalRequests",
                column: "RequesterUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillPaymentApprovalRequests");
        }
    }
}
