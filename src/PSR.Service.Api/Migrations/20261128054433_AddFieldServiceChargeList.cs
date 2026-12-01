using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PSR.Service.Api.Migrations
{
    /// <summary>Adds the field rate card alongside the in-house one. Both cards share the
    /// <c>service_charges</c> table; the reason is on <c>ServiceChargeKind</c>.</summary>
    public partial class AddFieldServiceChargeList : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every charge that exists today is billed at the bench or onto a PI, so the default
            // back-fills each one to the card it was already on.
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "service_charges",
                type: "varchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "InHouse")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_service_charges_kind",
                table: "service_charges",
                column: "kind");

            // The field card starts with the shop's Kerala society rate card (2026-12-01). The phone
            // lists the field card as soon as this API is live, before anyone has a desktop build
            // that can add field charges, so the card is filled in the same step that creates it.
            // An empty card would leave field technicians with nothing to bill.
            //
            // The rate card quotes each price with GST included. A charge is stored before tax with
            // its rate, as every in-house charge is, so each price is divided by 1.18 and rounded to
            // the paise. Each figure comes back to the quoted rupee under the per-charge tax
            // rounding that the server and the phone both apply (5500 = 4661.02 + 838.98). The
            // card's separate 1000 service charge column is not part of these prices.
            //
            // The field card is not a copy of the in-house card. Field and bench prices differ for
            // the same item (Stirrerboard is 750 at the bench and 1000 on a visit), and a copy would
            // put both on the phone under one name.
            migrationBuilder.Sql(@"
INSERT INTO `service_charges`
    (`name`, `charge`, `tax_percent`, `remarks`, `is_active`, `kind`, `created_at`, `updated_at`)
VALUES
    ('Mainboard + Sensor Board',             4661.02, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Stirrerboard',                          847.46, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Solar Charger board ECOD / SD',        1016.95, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Solar Charger board SV',                720.34, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Solar Charger board LG Spro / Conn+',   677.97, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('LSE Adaptor',                          1016.95, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('ECOD Adaptor',                         1016.95, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('LG Adaptor',                           1016.95, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Stirrer Adaptor',                      1016.95, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('DPST board',                           1186.44, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Back panel board ECOD',                1271.19, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Back panel board Rest',                 720.34, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Pump',                                  677.97, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Fullmachine others',                   5932.20, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)),
    ('Fullmachine ECOD',                    16525.42, 18.00, NULL, 1, 'Field', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removes the field charges nothing has billed yet. A field charge that a visit or a job
            // line already points at cannot be deleted, because both foreign keys are Restrict. That
            // row stays, and once the column is gone it reads as an ordinary charge. That keeps the
            // record of what was billed, at the cost of a duplicate name on the single remaining list.
            migrationBuilder.Sql(@"
DELETE sc FROM `service_charges` sc
WHERE sc.`kind` = 'Field'
  AND NOT EXISTS (SELECT 1 FROM `field_service_charges` f WHERE f.`service_charge_id` = sc.`id`)
  AND NOT EXISTS (SELECT 1 FROM `service_lines` l WHERE l.`service_charge_id` = sc.`id`);");

            migrationBuilder.DropIndex(
                name: "IX_service_charges_kind",
                table: "service_charges");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "service_charges");
        }
    }
}
