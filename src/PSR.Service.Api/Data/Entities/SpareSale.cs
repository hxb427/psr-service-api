namespace PSR.Service.Api.Data.Entities;

/// <summary>Where a sale line's rate came from. The party type picks the default column; a manager
/// may still type a one-off price, which is recorded as <see cref="Manual"/> so the register shows
/// that the rate was not the master rate.</summary>
public enum SaleRateType { Customer, Dealer, Manual }

/// <summary>A spare sale runs Pending → Invoiced. Cancelled is only reachable while still Pending —
/// once the invoice exists the goods have left the warehouse and reversing is a stock movement, not
/// a status change.</summary>
public enum SpareSaleStatus { Pending, Invoiced, Cancelled }

/// <summary>A direct (counter) sale of warehouse stock to a dealer or a walk-in customer — items billed
/// as goods rather than fitted as parts on a service job (legacy `sparesales` + generate_sale_pi_page).
///
/// The document chain mirrors the service side: generate a PI, mark payment received, then generate the
/// tax invoice. <b>None of it touches stock.</b> The goods leave on one explicit action — Mark as sold,
/// which stamps <see cref="SoldAt"/> and books the warehouse movement. Paperwork and stock were welded
/// together before: the invoice both billed the customer and emptied the shelf, so a sale invoiced for
/// goods handed over last week moved the stock a week late, and a sale settled in cash with no invoice
/// never moved it at all. Splitting them lets the two happen in either order, or only one of them.
///
/// A sale that has not been marked sold reserves nothing at all — not a quantity, not a claim. Both the
/// entry form and mark-sold read the plain warehouse balance, and mark-sold is where it is checked for
/// real, immediately before the units come out.</summary>
public class SpareSale : ITimestamps
{
    public long Id { get; set; }
    public string SaleNo { get; set; } = string.Empty;   // unique (SAL00001)
    /// <summary>A day, not an instant — the shop's calendar. See ServiceJob.DateReceived.</summary>
    public DateTime SaleDate { get; set; } = Common.ShopClock.Today;

    // The party is EITHER a dealer or a direct customer — never both (same rule as an inward job).
    public string CustomerType { get; set; } = "Direct";   // "Dealer" | "Direct"
    public long? DealerId { get; set; }
    public long? CustomerId { get; set; }

    // ----- the party's billing details, as they stood when the sale was entered -----
    //
    // Prefilled from the dealer or customer master on the entry form and then kept here, for the same
    // reason a line snapshots its item code and HSN: a master edited next month must not rewrite what
    // was billed last month. The generate forms open on these, falling back to the master for a sale
    // entered before the columns existed.
    //
    // The state is not decoration. Its GST code is what decides whether the document carries CGST + SGST
    // or IGST, and the form used to ask for it at the last possible moment — on the generate form, once
    // per document, with nothing kept. Asked at entry it is settled while the customer is still at the
    // counter, and it is also the column the register's statewise filter reads.
    public string? PartyAddress { get; set; }
    public string? PartyState { get; set; }
    public string? PartyStateCode { get; set; }

    public SpareSaleStatus Status { get; set; } = SpareSaleStatus.Pending;
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Pending;

    // Stamped back from the generated documents (the gate reads these).
    public string? PiNo { get; set; }
    public DateTime? PiDate { get; set; }
    public string? InvNo { get; set; }
    public DateTime? InvDate { get; set; }

    /// <summary>When the goods actually left the warehouse. Null until someone marks the sale sold;
    /// set is the ONLY state in which this sale has moved stock, and it is what the edit, cancel and
    /// return rules read. Nothing else — payment, PI, invoice — writes it.</summary>
    public DateTime? SoldAt { get; set; }
    public long? SoldByUserId { get; set; }

    // Line totals, excluding courier (courier is a per-document charge, entered at generation).
    public decimal TaxableAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }

    // ----- courier, carried on the sale so the generate form does not ask for it twice -----
    //
    // Courier is charged on the DOCUMENT, not on the sale — TotalAmount above still excludes it — but
    // it is entered on the generate form, and that form used to open blank every time. Someone who
    // typed the mode and the charge, previewed the PI and then decided not to save it lost both, and
    // had to type them again on the next attempt. Kept here they behave like every other detail of the
    // sale: entered once, and there next time.
    public string? CourierMode { get; set; }
    public decimal? CourierCharges { get; set; }

    public string? Remarks { get; set; }
    public bool IsDeleted { get; set; }

    public long CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<SpareSaleLine> Lines { get; set; } = new();

    /// <summary>Service charges added to the sale on its PI form. Billed on the PI and on the invoice after
    /// it; never stock — Mark as sold reads <see cref="Lines"/> only. See <see cref="SpareSaleCharge"/>.</summary>
    public List<SpareSaleCharge> Charges { get; set; } = new();
}

/// <summary>A service charge billed on a spare sale (fitting, testing, delivery work...), added on the PI
/// form. Kept apart from <see cref="SpareSaleLine"/> because a sale line is a part that leaves the
/// warehouse when the sale is marked sold, and a charge is not goods.
///
/// Name, rate and GST are snapshotted from the rate card when added, like a sale line's item code. Written
/// only when the PI that added it is generated (<see cref="AddedOnDocNo"/>), billed again by the tax
/// invoice, and removed with that PI if the PI is cleared.</summary>
public class SpareSaleCharge
{
    public long Id { get; set; }
    public long SpareSaleId { get; set; }
    public long ServiceChargeId { get; set; }

    public string Name { get; set; } = string.Empty;
    public int Qty { get; set; } = 1;
    /// <summary>Tax-EXCLUSIVE, as the rate card stores it and as a sale line is priced.</summary>
    public decimal UnitRate { get; set; }
    public decimal GstPercent { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>The PI it was added on. Clearing that PI removes the charge.</summary>
    public string AddedOnDocNo { get; set; } = string.Empty;
    public long CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public SpareSale Sale { get; set; } = null!;
}

/// <summary>One item on a spare sale. Code/name/HSN/GST are snapshotted at entry so a later edit to the
/// parts master never rewrites history, but <see cref="PartId"/> stays live because the invoice has to
/// decrement that part's warehouse balance.</summary>
public class SpareSaleLine
{
    public long Id { get; set; }
    public long SpareSaleId { get; set; }
    public long PartId { get; set; }

    public string ItemCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? HsnCode { get; set; }
    public string? Unit { get; set; }

    public int Qty { get; set; } = 1;
    public SaleRateType RateType { get; set; } = SaleRateType.Customer;
    /// <summary>Tax-EXCLUSIVE unit rate, matching how the parts master stores rates and how service
    /// lines are priced. Tax is added on top into <see cref="TaxAmount"/>.</summary>
    public decimal UnitRate { get; set; }
    public decimal GstPercent { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }               // taxable + tax

    /// <summary>The exact units that went out on this line, when the part is serial-tracked. Empty
    /// until the sale is marked sold, and empty for ever on a part sold by quantity — which is most of
    /// them. See <see cref="SpareSaleLineSerial"/>.</summary>
    public List<SpareSaleLineSerial> Serials { get; set; } = new();

    public SpareSale Sale { get; set; } = null!;
}

/// <summary>One serial-tracked unit that went out on a sale line — which box left the counter.
///
/// A serial-tracked part's warehouse stock is bought in as a quantity and is not named unit by unit
/// until it leaves the building. A sale is one of the two places that naming happens; the other is an
/// issue to a technician (<c>SerialService.CaptureOnIssueAsync</c>), and both name the units at the
/// moment the goods physically go, not when the paperwork for them is written.
///
/// So these rows are written by MARK-SOLD and at no other time, in the same transaction that debits
/// the warehouse and creates each unit's <c>component_serials</c> record. A sale being entered carries
/// quantities and nothing else — it reserves no stock and names no units, because until somebody hands
/// the goods over there is nothing to name: the counter does not know which boxes it will pull, and a
/// sale that is never completed should leave the serial ledger exactly as it found it.
///
/// That timing is also what makes a duplicate serial impossible rather than merely detected. There is
/// no window in which two sales hold the same number, since a serial reaches a sale and the ledger
/// together: the second counter to try it is refused by the unique index on
/// <c>component_serials (part_id, serial_number)</c>, which <c>SpareSalesEndpoints.SerialRefusalAsync</c>
/// turns into a sentence naming the unit and where it already is.
///
/// Kept as a serial NUMBER rather than a foreign key to <c>component_serials</c>: undoing a sale
/// withdraws the unit records it created (see <c>SerialService.WithdrawSaleUnitAsync</c>), and a key
/// would either block that or cascade these rows away with it. <see cref="PartId"/> is denormalised
/// off the line because a serial is only ever unique within a part, and every lookup here asks about
/// the pair. The sale is reached through the line rather than carried here as well — a second column
/// for it would need either a foreign key that collides with the line's own cascade, or no key at all
/// and the chance to drift away from the line it hangs off.</summary>
public class SpareSaleLineSerial
{
    public long Id { get; set; }
    public long SpareSaleLineId { get; set; }
    public long PartId { get; set; }
    public string SerialNumber { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public SpareSaleLine Line { get; set; } = null!;
}

/// <summary>Goods coming back from an invoiced sale.
///
/// A return is its own record rather than a status on the sale, because it is a separate event with its
/// own date, reason and quantities — a customer may bring back two of the five they bought, and may do
/// it twice. The sale itself is never rewritten: it still says what was sold and invoiced, and the
/// returns hanging off it say what came back. That is what makes the pair auditable, and it is why
/// cancelling an invoiced sale stays forbidden.
///
/// Stock goes back to the warehouse when the return is recorded, through the ledger, so the movement
/// carries a SALE_RETURN reference instead of an anonymous adjustment.</summary>
public class SpareSaleReturn : ITimestamps
{
    public long Id { get; set; }
    public long SpareSaleId { get; set; }
    public string ReturnNo { get; set; } = string.Empty;   // unique (SRT00001)
    /// <summary>A day, not an instant — the shop's calendar.</summary>
    public DateTime ReturnDate { get; set; } = Common.ShopClock.Today;

    /// <summary>Why it came back. Required — a return that moves stock without a reason is the thing
    /// a stock audit cannot explain later.</summary>
    public string Reason { get; set; } = string.Empty;

    public long CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<SpareSaleReturnLine> Lines { get; set; } = new();
}

/// <summary>One part coming back on a return. Code is snapshotted like the sale line's, so the record
/// still reads correctly after a parts-master rename.</summary>
public class SpareSaleReturnLine
{
    public long Id { get; set; }
    public long SpareSaleReturnId { get; set; }
    public long PartId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public int Qty { get; set; }

    public SpareSaleReturn Return { get; set; } = null!;
}
