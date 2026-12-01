using System.ComponentModel.DataAnnotations;

namespace PSR.Service.Api.Reference;

// Pricing fields are nullable: omitted (null) for non-pricing roles via role-aware projection.
public record PartDto(
    long Id,
    string ItemCode,
    string Name,
    string? Category,
    string? Unit,
    bool IsSerialTracked,
    string? Remarks,
    bool IsActive,
    decimal? PurchaseRate,
    decimal? DealerRate,
    decimal? CustomerRate,
    decimal? GstPercent,
    string? HsnCode);

public record CreatePartRequest(
    [Required, StringLength(50, MinimumLength = 1)] string ItemCode,
    [Required, StringLength(255, MinimumLength = 1)] string Name,
    [StringLength(100)] string? Category,
    [StringLength(20)] string? Unit,
    [Range(0, 99999999)] decimal PurchaseRate,
    [Range(0, 99999999)] decimal DealerRate,
    [Range(0, 99999999)] decimal CustomerRate,
    [StringLength(20)] string? HsnCode,
    [Range(0, 100)] decimal GstPercent,
    bool IsSerialTracked,
    [StringLength(500)] string? Remarks);

public record UpdatePartRequest(
    [Required, StringLength(255, MinimumLength = 1)] string Name,
    [StringLength(100)] string? Category,
    [StringLength(20)] string? Unit,
    [Range(0, 99999999)] decimal PurchaseRate,
    [Range(0, 99999999)] decimal DealerRate,
    [Range(0, 99999999)] decimal CustomerRate,
    [StringLength(20)] string? HsnCode,
    [Range(0, 100)] decimal GstPercent,
    bool IsSerialTracked,
    [StringLength(500)] string? Remarks);

// Serial-tracking config toggle (grid one-tap; avoids resending the full part on PUT).
public record SetSerialTrackingRequest(bool Enabled);

/// <summary>Charge and TaxPercent are null for non-pricing roles, the same way PartDto strips a part's
/// rates. A technician picks which charges a job carries; what the customer is billed for them is not
/// theirs to see, and the server prices the line from its own copy either way.
///
/// <paramref name="Kind"/> is the rate card the charge is on, "InHouse" or "Field". It is the last
/// field so clients built before the field card existed still read the rest of the record.</summary>
public record ServiceChargeDto(long Id, string Name, decimal? Charge, decimal? TaxPercent, string? Remarks, bool IsActive,
    string Kind = "InHouse");

/// <param name="Kind">The card the new charge goes on: "InHouse" or "Field". Absent means
/// in-house, so a client from before the field card keeps adding to the card it always added to.
/// It cannot be changed after creation, so <see cref="UpdateServiceChargeRequest"/> does not
/// carry it.</param>
public record CreateServiceChargeRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    [Range(0, 99999999)] decimal Charge,
    [Range(0, 100)] decimal TaxPercent,
    [StringLength(500)] string? Remarks,
    [StringLength(16)] string? Kind = null);

public record UpdateServiceChargeRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    [Range(0, 99999999)] decimal Charge,
    [Range(0, 100)] decimal TaxPercent,
    [StringLength(500)] string? Remarks);

// Personal usage ranking for the add-line picker. Ordered most-used first; carries no pricing, so
// unlike PartDto it needs no role-aware projection.
public record TopUsedPartRow(long PartId, string ItemCode, string Name, int UseCount, DateTime LastUsedAt);

public record TopUsedChargeRow(long ServiceChargeId, string Name, int UseCount, DateTime LastUsedAt);

public record TopUsedResponse(List<TopUsedPartRow> Parts, List<TopUsedChargeRow> ServiceCharges);

/// <summary>One previously-written complaint or cause, with how often the caller has used it. The text
/// IS the key - there is no catalogue of causes to carry an id for.</summary>
public record TopPhraseRow(string Text, int UseCount, DateTime LastUsedAt);

public record TopPhrasesResponse(List<TopPhraseRow> Complaints, List<TopPhraseRow> Causes);

// Geography reference, for the field forms' state/district pickers. No pricing, no role projection.
public record StateDto(int Id, string Name);

public record DistrictDto(int Id, int StateId, string Name);

public record DealerDto(long Id, string Name, int WarrantyMonths,
    string? Address, string? Gstin, string? State, string? StateCode, string? Remarks, bool IsActive);

public record CreateDealerRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    [Range(0, 600)] int WarrantyMonths,
    [StringLength(500)] string? Address,
    [StringLength(20)] string? Gstin,
    [StringLength(60)] string? State,
    [StringLength(10)] string? StateCode,
    [StringLength(500)] string? Remarks);

public record UpdateDealerRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    [Range(0, 600)] int WarrantyMonths,
    [StringLength(500)] string? Address,
    [StringLength(20)] string? Gstin,
    [StringLength(60)] string? State,
    [StringLength(10)] string? StateCode,
    [StringLength(500)] string? Remarks);
