using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OrthoFlowAI.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceNumberPerClinic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_invoices_invoice_number",
                table: "invoices");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_clinic_id_invoice_number",
                table: "invoices",
                columns: new[] { "clinic_id", "invoice_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_invoices_clinic_id_invoice_number",
                table: "invoices");

            migrationBuilder.CreateIndex(
                name: "IX_invoices_invoice_number",
                table: "invoices",
                column: "invoice_number",
                unique: true);
        }
    }
}
