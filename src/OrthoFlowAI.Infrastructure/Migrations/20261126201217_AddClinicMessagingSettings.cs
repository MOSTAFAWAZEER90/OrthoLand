using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrthoFlowAI.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicMessagingSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clinic_messaging_settings",
                columns: table => new
                {
                    id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    whatsapp_enabled = table.Column<bool>(type: "bit", nullable: false),
                    whatsapp_phone_number_id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    whatsapp_business_account_id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    whatsapp_display_number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    whatsapp_access_token_encrypted = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    appointment_reminder_template = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    installment_due_soon_template = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    installment_overdue_template = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    payment_received_template = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    last_test_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    last_test_succeeded = table.Column<bool>(type: "bit", nullable: true),
                    last_test_message = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    appointment_reminder_7_days = table.Column<bool>(type: "bit", nullable: false),
                    appointment_reminder_3_days = table.Column<bool>(type: "bit", nullable: false),
                    appointment_reminder_1_day = table.Column<bool>(type: "bit", nullable: false),
                    appointment_reminder_2_hours = table.Column<bool>(type: "bit", nullable: false),
                    installment_reminders = table.Column<bool>(type: "bit", nullable: false),
                    missed_appointment_follow_up = table.Column<bool>(type: "bit", nullable: false),
                    birthday_greetings = table.Column<bool>(type: "bit", nullable: false),
                    weekly_treatment_tips = table.Column<bool>(type: "bit", nullable: false),
                    monthly_progress_report = table.Column<bool>(type: "bit", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    created_by = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    updated_by = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    clinic_id = table.Column<string>(type: "nvarchar(450)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinic_messaging_settings", x => x.id);
                    table.ForeignKey(
                        name: "FK_clinic_messaging_settings_clinics_clinic_id",
                        column: x => x.clinic_id,
                        principalTable: "clinics",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_clinic_messaging_settings_clinic_id",
                table: "clinic_messaging_settings",
                column: "clinic_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "clinic_messaging_settings");
        }
    }
}
