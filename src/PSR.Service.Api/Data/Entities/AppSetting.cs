namespace PSR.Service.Api.Data.Entities;

/// <summary>Key/value application settings — admin-editable feature toggles (e.g. whether invoice
/// generation is allowed). Read by everyone; written only by admins.</summary>
public class AppSetting
{
    public string Key { get; set; } = string.Empty;   // PK
    public string Value { get; set; } = string.Empty;
}

public static class SettingKeys
{
    /// <summary>Whether a tax invoice may be raised against SERVICE jobs. Kept under its original key
    /// so an existing setting keeps its meaning.</summary>
    public const string InvoiceGenerationEnabled = "invoice_generation_enabled";

    /// <summary>Whether a tax invoice may be raised against SPARE SALES. Separate from the service
    /// switch because the two are different books — stopping counter-sale billing while service billing
    /// continues (or the reverse) is the whole point of having a switch.</summary>
    public const string SaleInvoiceGenerationEnabled = "sale_invoice_generation_enabled";

    /// <summary>Oldest WPF desktop client allowed to talk to this API. Clients below it get
    /// 426 Upgrade Required on everything except /health, /app-version and /app-versions, which is what
    /// makes a mandatory update actually mandatory — the app is useless until updated. "0.0.0" = no floor.
    ///
    /// Keeps its original key, and remains the floor applied to any caller that sends no X-Client-Id:
    /// desktop builds already in the field predate that header and must keep behaving as they did.</summary>
    public const string MinClientVersion = "min_client_version";

    /// <summary>Oldest Android field-portal build allowed to talk to this API. Separate from the desktop
    /// floor because the two apps are versioned independently — the field portal is on 0.x while the
    /// desktop app is past 1.2, so one shared number could only ever lock out one of them.
    ///
    /// Leave at "0.0.0" until the in-app updater is actually shipping builds: a floor with no delivery
    /// mechanism is not a mandatory update, it is a brick, and the phone has no other way back.</summary>
    public const string MinFieldPortalVersion = "min_field_portal_version";

    /// <summary>Warranty length in months to assume when a machine's dealer cannot be resolved — a
    /// direct-customer job, or a warranty check typed against a serial that was never inwarded here.
    /// 0 = no fallback, which leaves the verdict UNKNOWN exactly as before. Same convention as
    /// Dealer.WarrantyMonths, where 0 also means "not known".</summary>
    public const string DefaultWarrantyMonths = "default_warranty_months";

    /// <summary>Whether the figures on a PI / invoice / DC may be typed over on the generate form
    /// (the legacy app's manager-only rate and quantity boxes). On by default, so switching it off is
    /// a deliberate act: with it off the document bills exactly what the job's own service lines add
    /// up to, and nobody can hand-price a unit on the way out.</summary>
    public const string DocumentLineEditEnabled = "document_line_edit_enabled";

    /// <summary>The standing charge for attending a field visit, in rupees — what the shop asks for
    /// turning up, before any parts or service charges. The field portal adds it to a service entry by
    /// default and the technician may take it off; the figure itself is the office's to set.
    ///
    /// 0 = the shop does not charge for attendance, and the phone then does not offer the box at all:
    /// a tick that adds nothing is a question nobody should have to answer. Flat, with no tax of its
    /// own — unlike a service charge, which carries its own rate.</summary>
    public const string FieldVisitCharge = "field_visit_charge";

    /// <summary>What <see cref="FieldVisitCharge"/> is called on the phone, the receipt and the
    /// office's record of the visit. Absent = <see cref="Settings.FieldVisitChargeOptions.DefaultName1"/>.</summary>
    public const string FieldVisitChargeName = "field_visit_charge_name";

    /// <summary>The second visit charge a technician may pick INSTEAD of the first — never as well as
    /// it. Seeded as the additional machine charge: a service entry is one machine, so the second
    /// machine serviced at the same site on the same trip is billed this rather than a second full
    /// attendance fee. Same rules as the first: flat, no GST, 0 = not offered.
    ///
    /// Numbered rather than named after its purpose because the name is the office's to change
    /// (<see cref="FieldVisitCharge2Name"/>); the key is what phone drafts and requests refer to.</summary>
    public const string FieldVisitCharge2 = "field_visit_charge_2";

    /// <summary>What <see cref="FieldVisitCharge2"/> is called. Absent =
    /// <see cref="Settings.FieldVisitChargeOptions.DefaultName2"/>.</summary>
    public const string FieldVisitCharge2Name = "field_visit_charge_2_name";

    /// <summary>Whether the Global Search page may edit a booked job's descriptive fields directly
    /// (the legacy app's "Edit Service Record"). Off unless an admin turns it on: it rewrites what a
    /// record says about a machine without the workflow having moved, so it is a correction tool for
    /// mis-typed inward entries, not a normal way to work.</summary>
    public const string ServiceRecordEditEnabled = "service_record_edit_enabled";
}
