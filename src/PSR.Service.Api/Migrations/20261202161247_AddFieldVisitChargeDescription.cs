using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PSR.Service.Api.Migrations
{
    /// <summary>
    /// A visit may now bill one of TWO visit charges — the field visit charge, or the additional machine
    /// charge billed instead of it for a second machine at the same site — so the visit has to say which.
    /// It says so by the name the charge had when the visit was filed, snapshotted like every other
    /// figure on it; see <c>FieldService.VisitChargeDescription</c>.
    ///
    /// Every visit charged before this was the field visit charge, there being no other, so those rows
    /// are given that name here rather than left for each client to guess at. Visits with no visit
    /// charge stay null.
    /// </summary>
    public partial class AddFieldVisitChargeDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "visit_charge_description",
                table: "field_services",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.Sql(
                "UPDATE field_services SET visit_charge_description = 'Field visit charge' " +
                "WHERE visit_charge_applied = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "visit_charge_description",
                table: "field_services");
        }
    }
}
