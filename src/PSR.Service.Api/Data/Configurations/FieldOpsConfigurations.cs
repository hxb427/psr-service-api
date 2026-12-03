using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PSR.Service.Api.Data.Entities;

namespace PSR.Service.Api.Data.Configurations;

public class StockIssueSerialConfiguration : IEntityTypeConfiguration<StockIssueSerial>
{
    public void Configure(EntityTypeBuilder<StockIssueSerial> b)
    {
        b.ToTable("stock_issue_serials");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.StockMovementId).HasColumnName("stock_movement_id");
        b.Property(x => x.ComponentSerialId).HasColumnName("component_serial_id");
        b.Property(x => x.AckStatus).HasColumnName("ack_status").HasConversion<string>().HasMaxLength(16);

        b.HasOne<StockMovement>().WithMany().HasForeignKey(x => x.StockMovementId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ComponentSerial>().WithMany().HasForeignKey(x => x.ComponentSerialId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StockMovementId);
        b.HasIndex(x => x.ComponentSerialId);
    }
}

public class StockIssueAckConfiguration : IEntityTypeConfiguration<StockIssueAck>
{
    public void Configure(EntityTypeBuilder<StockIssueAck> b)
    {
        b.ToTable("stock_issue_acks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.StockMovementId).HasColumnName("stock_movement_id");
        b.Property(x => x.QtyReceived).HasColumnName("qty_received");
        b.Property(x => x.QtyDefective).HasColumnName("qty_defective");
        b.Property(x => x.QtyMissing).HasColumnName("qty_missing");
        b.Property(x => x.Remarks).HasColumnName("remarks").HasMaxLength(500);
        b.Property(x => x.AckedByUserId).HasColumnName("acked_by_user_id");
        b.Property(x => x.AckedAt).HasColumnName("acked_at");

        // Mapped through the navigation rather than the bare foreign key so that an ack added alongside
        // a brand-new movement still gets its id: without a reference to fix up from, EF writes whatever
        // is in the column, and an unsaved movement's id is 0.
        b.HasOne(x => x.StockMovement).WithMany().HasForeignKey(x => x.StockMovementId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.StockMovementId).IsUnique();
    }
}

public class StockReturnSerialConfiguration : IEntityTypeConfiguration<StockReturnSerial>
{
    public void Configure(EntityTypeBuilder<StockReturnSerial> b)
    {
        b.ToTable("stock_return_serials");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.StockReturnId).HasColumnName("stock_return_id");
        b.Property(x => x.ComponentSerialId).HasColumnName("component_serial_id");
        b.Property(x => x.Defective).HasColumnName("defective");
        b.Property(x => x.AckStatus).HasColumnName("ack_status").HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.AckedByUserId).HasColumnName("acked_by_user_id");
        b.Property(x => x.AckedAt).HasColumnName("acked_at");

        b.HasOne<StockReturn>().WithMany().HasForeignKey(x => x.StockReturnId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ComponentSerial>().WithMany().HasForeignKey(x => x.ComponentSerialId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.StockReturnId);
    }
}

public class TechnicianTransferConfiguration : IEntityTypeConfiguration<TechnicianTransfer>
{
    public void Configure(EntityTypeBuilder<TechnicianTransfer> b)
    {
        b.ToTable("technician_transfers");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.TransferNo).HasColumnName("transfer_no").HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.TransferNo).IsUnique();
        b.Property(x => x.FromTechnicianId).HasColumnName("from_technician_id");
        b.Property(x => x.ToTechnicianId).HasColumnName("to_technician_id");
        b.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
        // False for existing rows: their quantity has not left the sender yet.
        b.Property(x => x.SenderDebitedOnSend).HasColumnName("sender_debited_on_send").HasDefaultValue(false);
        b.Property(x => x.Remarks).HasColumnName("remarks").HasMaxLength(500);
        b.Property(x => x.AcknowledgedAt).HasColumnName("acknowledged_at");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        b.HasMany(x => x.Lines).WithOne(x => x.Transfer)
            .HasForeignKey(x => x.TransferId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.FromTechnicianId);
        b.HasIndex(x => x.ToTechnicianId);
        b.HasIndex(x => x.Status);
    }
}

public class TechnicianTransferLineConfiguration : IEntityTypeConfiguration<TechnicianTransferLine>
{
    public void Configure(EntityTypeBuilder<TechnicianTransferLine> b)
    {
        b.ToTable("technician_transfer_lines");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.TransferId).HasColumnName("transfer_id");
        b.Property(x => x.PartId).HasColumnName("part_id");
        b.Property(x => x.Qty).HasColumnName("qty");
        b.Property(x => x.QtyReceived).HasColumnName("qty_received");
        b.Property(x => x.QtyDefective).HasColumnName("qty_defective");
        b.Property(x => x.QtyMissing).HasColumnName("qty_missing");

        b.HasOne<Part>().WithMany().HasForeignKey(x => x.PartId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Serials).WithOne(x => x.Line)
            .HasForeignKey(x => x.TransferLineId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class TechnicianTransferSerialConfiguration : IEntityTypeConfiguration<TechnicianTransferSerial>
{
    public void Configure(EntityTypeBuilder<TechnicianTransferSerial> b)
    {
        b.ToTable("technician_transfer_serials");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.TransferLineId).HasColumnName("transfer_line_id");
        b.Property(x => x.ComponentSerialId).HasColumnName("component_serial_id");
        b.Property(x => x.AckStatus).HasColumnName("ack_status").HasConversion<string>().HasMaxLength(16);

        b.HasOne<ComponentSerial>().WithMany().HasForeignKey(x => x.ComponentSerialId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class FieldServiceConfiguration : IEntityTypeConfiguration<FieldService>
{
    public void Configure(EntityTypeBuilder<FieldService> b)
    {
        b.ToTable("field_services");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.ServiceNo).HasColumnName("service_no").HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.ServiceNo).IsUnique();
        b.Property(x => x.TechnicianId).HasColumnName("technician_id");
        b.Property(x => x.TicketId).HasColumnName("ticket_id").HasMaxLength(36);
        b.Property(x => x.TicketNumber).HasColumnName("ticket_number").HasMaxLength(64);
        b.Property(x => x.FieldCallId).HasColumnName("field_call_id");
        b.Property(x => x.CustomerName).HasColumnName("customer_name").HasMaxLength(200).IsRequired();
        b.Property(x => x.CustomerId).HasColumnName("customer_id");
        b.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(50);
        b.Property(x => x.Place).HasColumnName("place").HasMaxLength(200);
        b.Property(x => x.MachineSerial).HasColumnName("machine_serial").HasMaxLength(100);
        b.Property(x => x.Complaint).HasColumnName("complaint").HasMaxLength(1000);
        b.Property(x => x.Cause).HasColumnName("cause").HasMaxLength(1000);
        b.Property(x => x.WorkDone).HasColumnName("work_done").HasMaxLength(1000);
        b.Property(x => x.Remarks).HasColumnName("remarks").HasMaxLength(500);

        // Existing rows predate the commercial half; Customer is what they were priced at, so the
        // default is the truth about them rather than a placeholder.
        b.Property(x => x.RateType).HasColumnName("rate_type").HasConversion<string>()
            .HasMaxLength(16).HasDefaultValue(FieldRateType.Customer);
        // False for existing rows: the visit charge did not exist when they were filed, so none of
        // them had one — which is exactly what the default says about them.
        b.Property(x => x.VisitChargeApplied).HasColumnName("visit_charge_applied").HasDefaultValue(false);
        b.Property(x => x.VisitChargeAmount).HasColumnName("visit_charge_amount").HasPrecision(12, 2);
        b.Property(x => x.VisitChargeDescription).HasColumnName("visit_charge_description").HasMaxLength(100);
        b.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.WarrantyStatus).HasColumnName("warranty_status").HasConversion<string>().HasMaxLength(10);

        b.Property(x => x.TaxableAmount).HasColumnName("taxable_amount").HasPrecision(12, 2);
        b.Property(x => x.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
        b.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(12, 2);
        b.Property(x => x.AmountPayable).HasColumnName("amount_payable").HasPrecision(12, 2);

        b.Property(x => x.LocationLabel).HasColumnName("location_label").HasMaxLength(200);
        // 6 decimal places is about 11 cm at the equator - finer than any phone's fix, and far finer
        // than the question "was the technician at this dairy" needs answered.
        b.Property(x => x.Latitude).HasColumnName("latitude").HasPrecision(9, 6);
        b.Property(x => x.Longitude).HasColumnName("longitude").HasPrecision(9, 6);
        b.Property(x => x.StateId).HasColumnName("state_id");
        b.Property(x => x.DistrictId).HasColumnName("district_id");

        b.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");

        // Restrict as well: the call is the register's account of why this visit happened, and a
        // register entry must not be deletable out from under the visit that answers it.
        b.HasOne<FieldCall>().WithMany().HasForeignKey(x => x.FieldCallId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<IndianState>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<District>().WithMany().HasForeignKey(x => x.DistrictId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.Lines).WithOne(x => x.FieldService)
            .HasForeignKey(x => x.FieldServiceId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Charges).WithOne(x => x.FieldService)
            .HasForeignKey(x => x.FieldServiceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.TechnicianId);
        b.HasIndex(x => x.CreatedAt);
        // Not unique: a ticket that needs a second visit gets a second service record, and the ticket
        // only closes once the last of them is done. The index is what makes "has this ticket been
        // serviced yet" a lookup rather than a scan.
        b.HasIndex(x => x.TicketId);
        // Not unique either, and for the same reason: a call left incomplete collects a second visit.
        // EF adds this index for the foreign key regardless; it is named here so the intent is on the
        // page next to the one above it.
        b.HasIndex(x => x.FieldCallId);
    }
}

public class FieldServiceLineConfiguration : IEntityTypeConfiguration<FieldServiceLine>
{
    public void Configure(EntityTypeBuilder<FieldServiceLine> b)
    {
        b.ToTable("field_service_lines");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.FieldServiceId).HasColumnName("field_service_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.PartId).HasColumnName("part_id");
        b.Property(x => x.Qty).HasColumnName("qty");
        b.Property(x => x.UnitPrice).HasColumnName("unit_price").HasPrecision(12, 2);
        b.Property(x => x.Amount).HasColumnName("amount").HasPrecision(12, 2);
        b.Property(x => x.GstPercent).HasColumnName("gst_percent").HasPrecision(5, 2);
        b.Property(x => x.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
        b.Property(x => x.SerialNo).HasColumnName("serial_no").HasMaxLength(128);
        b.Property(x => x.Defective).HasColumnName("defective");
        // No default. Every existing row is backfilled by the migration to what it actually billed —
        // true for a fitted part, false for a collected unit — because the totals already stored on
        // those visits were computed that way, and a default would have to be wrong for one of them.
        b.Property(x => x.Billable).HasColumnName("billable");

        b.HasOne<Part>().WithMany().HasForeignKey(x => x.PartId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>One snapshotted service charge on a visit. Restrict on the catalogue row, not Cascade: a
/// reference row that field records point at must not be deletable out from under them, and the
/// snapshot here means the record still reads correctly after the catalogue row is deactivated.</summary>
public class FieldServiceChargeConfiguration : IEntityTypeConfiguration<FieldServiceCharge>
{
    public void Configure(EntityTypeBuilder<FieldServiceCharge> b)
    {
        b.ToTable("field_service_charges");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.FieldServiceId).HasColumnName("field_service_id");
        b.Property(x => x.ServiceChargeId).HasColumnName("service_charge_id");
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(200);
        b.Property(x => x.Amount).HasColumnName("amount").HasPrecision(12, 2);
        b.Property(x => x.TaxPercent).HasColumnName("tax_percent").HasPrecision(5, 2);
        b.Property(x => x.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);

        b.HasOne<ServiceCharge>().WithMany().HasForeignKey(x => x.ServiceChargeId)
            .OnDelete(DeleteBehavior.Restrict);
        // One row per charge per visit. The form offers each charge once, and a duplicate could only
        // ever be a double-tap or a replayed request — both of which would bill the customer twice.
        b.HasIndex(x => new { x.FieldServiceId, x.ServiceChargeId }).IsUnique();
    }
}

public class FieldSaleConfiguration : IEntityTypeConfiguration<FieldSale>
{
    public void Configure(EntityTypeBuilder<FieldSale> b)
    {
        b.ToTable("field_sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.SaleNo).HasColumnName("sale_no").HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.SaleNo).IsUnique();
        b.Property(x => x.TechnicianId).HasColumnName("technician_id");
        b.Property(x => x.CustomerName).HasColumnName("customer_name").HasMaxLength(200).IsRequired();
        b.Property(x => x.CustomerId).HasColumnName("customer_id");
        b.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(50);
        b.Property(x => x.Place).HasColumnName("place").HasMaxLength(200);
        b.Property(x => x.Remarks).HasColumnName("remarks").HasMaxLength(500);

        b.Property(x => x.RateType).HasColumnName("rate_type").HasConversion<string>()
            .HasMaxLength(16).HasDefaultValue(FieldRateType.Customer);
        b.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.TaxableAmount).HasColumnName("taxable_amount").HasPrecision(12, 2);
        b.Property(x => x.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
        b.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(12, 2);
        b.Property(x => x.LocationLabel).HasColumnName("location_label").HasMaxLength(200);
        b.Property(x => x.Latitude).HasColumnName("latitude").HasPrecision(9, 6);
        b.Property(x => x.Longitude).HasColumnName("longitude").HasPrecision(9, 6);
        b.Property(x => x.StateId).HasColumnName("state_id");
        b.Property(x => x.DistrictId).HasColumnName("district_id");

        b.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");

        b.HasOne<IndianState>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<District>().WithMany().HasForeignKey(x => x.DistrictId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.Lines).WithOne(x => x.FieldSale)
            .HasForeignKey(x => x.FieldSaleId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.TechnicianId);
        b.HasIndex(x => x.CreatedAt);
    }
}

public class FieldSaleLineConfiguration : IEntityTypeConfiguration<FieldSaleLine>
{
    public void Configure(EntityTypeBuilder<FieldSaleLine> b)
    {
        b.ToTable("field_sale_lines");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.FieldSaleId).HasColumnName("field_sale_id");
        b.Property(x => x.PartId).HasColumnName("part_id");
        b.Property(x => x.Qty).HasColumnName("qty");
        b.Property(x => x.UnitPrice).HasColumnName("unit_price").HasPrecision(12, 2);
        b.Property(x => x.Amount).HasColumnName("amount").HasPrecision(12, 2);
        b.Property(x => x.GstPercent).HasColumnName("gst_percent").HasPrecision(5, 2);
        b.Property(x => x.TaxAmount).HasColumnName("tax_amount").HasPrecision(12, 2);
        b.Property(x => x.SerialNo).HasColumnName("serial_no").HasMaxLength(128);

        b.HasOne<Part>().WithMany().HasForeignKey(x => x.PartId).OnDelete(DeleteBehavior.Restrict);
    }
}
