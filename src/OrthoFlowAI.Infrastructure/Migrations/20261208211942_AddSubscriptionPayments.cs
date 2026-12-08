using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrthoFlowAI.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "subscription_payments",
                columns: table => new
                {
                    id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    plan = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    months = table.Column<int>(type: "int", nullable: false),
                    amount_cents = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    provider = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    provider_order_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    provider_intention_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    provider_transaction_id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    paid_with = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    paid_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    failure_reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    requested_by_user_id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    new_end_date = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    created_by = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    updated_by = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    clinic_id = table.Column<string>(type: "nvarchar(450)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscription_payments", x => x.id);
                    table.ForeignKey(
                        name: "FK_subscription_payments_clinics_clinic_id",
                        column: x => x.clinic_id,
                        principalTable: "clinics",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_subscription_payments_clinic_id_created_at",
                table: "subscription_payments",
                columns: new[] { "clinic_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_subscription_payments_provider_order_id",
                table: "subscription_payments",
                column: "provider_order_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subscription_payments");
        }
    }
}
