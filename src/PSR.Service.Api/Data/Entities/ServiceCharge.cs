namespace PSR.Service.Api.Data.Entities;

public class ServiceCharge : ITimestamps
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;   // legacy "Item"
    public decimal Charge { get; set; }
    public decimal TaxPercent { get; set; }
    public string? Remarks { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Which rate card the charge is on. Fixed when the charge is created: see
    /// <see cref="ServiceChargeKind"/>.</summary>
    public ServiceChargeKind Kind { get; set; } = ServiceChargeKind.InHouse;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>The shop keeps two rate cards. The same job costs a different amount at the bench and at
/// a customer's site, so a field visit and a bench job never share a price.
///
/// <list type="bullet">
/// <item><see cref="InHouse"/>: work done at the service centre. These go onto a service job's lines
/// and from there onto its PI and invoice. Every charge that existed before the field card is one of
/// these.</item>
/// <item><see cref="Field"/>: work done on a field visit, billed on the technician's receipt from the
/// field portal.</item>
/// </list>
///
/// Both cards are kept in the one <c>service_charges</c> table rather than in two tables. Every past
/// visit, every saved draft on a technician's phone and every bench job line refers to a charge by its
/// id. Two tables would each number their rows from 1, so a draft saved the day before the field card
/// arrived would come back holding an id that now means a different charge on the other card, and
/// would bill it without any error.
///
/// A charge cannot move between cards. Retire it and add it to the other card instead, so the
/// charge each job and visit points at stays on the card it was billed from.</summary>
public enum ServiceChargeKind { InHouse, Field }
