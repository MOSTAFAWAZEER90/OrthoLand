using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrthoFlowAI.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientFileRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "share_code",
                table: "clinics",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "patient_file_requests",
                columns: table => new
                {
                    id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    requester_clinic_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    requester_user_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    requester_name = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    source_clinic_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    patient_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    patient_phone = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    expires_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    decided_by_user_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    decided_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    decline_reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    source_patient_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    received_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    imported_patient_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    created_by = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    updated_by = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_file_requests", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_clinics_share_code",
                table: "clinics",
                column: "share_code",
                unique: true,
                filter: "[share_code] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_patient_file_requests_requester_clinic_id_created_at",
                table: "patient_file_requests",
                columns: new[] { "requester_clinic_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_patient_file_requests_source_clinic_id_created_at",
                table: "patient_file_requests",
                columns: new[] { "source_clinic_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "patient_file_requests");

            migrationBuilder.DropIndex(
                name: "IX_clinics_share_code",
                table: "clinics");

            migrationBuilder.DropColumn(
                name: "share_code",
                table: "clinics");
        }
    }
}
