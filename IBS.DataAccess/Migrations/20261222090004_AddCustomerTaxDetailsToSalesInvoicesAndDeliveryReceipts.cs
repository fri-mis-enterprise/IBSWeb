using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBS.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerTaxDetailsToSalesInvoicesAndDeliveryReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "has_ewt",
                table: "filpride_sales_invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "has_wvat",
                table: "filpride_sales_invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "vat_type",
                table: "filpride_sales_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "customer_vat_type",
                table: "filpride_delivery_receipts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "has_ewt",
                table: "filpride_delivery_receipts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "has_wvat",
                table: "filpride_delivery_receipts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(
                """
                UPDATE filpride_sales_invoices AS invoice
                SET vat_type = COALESCE(slip.vat_type, customer.vat_type),
                    has_ewt = COALESCE(slip.has_ewt, customer.with_holding_tax),
                    has_wvat = COALESCE(slip.has_wvat, customer.with_holding_vat)
                FROM filpride_sales_invoices AS source
                INNER JOIN filpride_customers AS customer ON customer.customer_id = source.customer_id
                LEFT JOIN filpride_customer_order_slips AS slip ON slip.customer_order_slip_id = source.customer_order_slip_id
                WHERE invoice.sales_invoice_id = source.sales_invoice_id;

                UPDATE filpride_delivery_receipts AS receipt
                SET customer_vat_type = COALESCE(slip.vat_type, customer.vat_type),
                    has_ewt = COALESCE(slip.has_ewt, customer.with_holding_tax),
                    has_wvat = COALESCE(slip.has_wvat, customer.with_holding_vat)
                FROM filpride_delivery_receipts AS source
                INNER JOIN filpride_customers AS customer ON customer.customer_id = source.customer_id
                LEFT JOIN filpride_customer_order_slips AS slip ON slip.customer_order_slip_id = source.customer_order_slip_id
                WHERE receipt.delivery_receipt_id = source.delivery_receipt_id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "has_ewt",
                table: "filpride_sales_invoices");

            migrationBuilder.DropColumn(
                name: "has_wvat",
                table: "filpride_sales_invoices");

            migrationBuilder.DropColumn(
                name: "vat_type",
                table: "filpride_sales_invoices");

            migrationBuilder.DropColumn(
                name: "customer_vat_type",
                table: "filpride_delivery_receipts");

            migrationBuilder.DropColumn(
                name: "has_ewt",
                table: "filpride_delivery_receipts");

            migrationBuilder.DropColumn(
                name: "has_wvat",
                table: "filpride_delivery_receipts");
        }
    }
}
