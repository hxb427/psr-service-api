namespace PSR.Service.Api.MachineTests;

/// <summary>IN / OUT / UNKNOWN from a purchase date and a term. One place, because three routes answer
/// the question (a serial lookup, the SN Info search, and a dealer picked by hand) and a unit must read
/// the same in all of them.</summary>
public static class WarrantyVerdict
{
    public const string In = "IN";
    public const string Out = "OUT";
    public const string Unknown = "UNKNOWN";

    /// <summary>The verdict today. The shop's today, not UtcNow: on UtcNow the verdict flipped a day
    /// early for the five and a half hours after midnight here, which is a warranty claim answered
    /// wrongly.</summary>
    public static (string Status, DateTime? Expiry) Compute(DateTime? invoiceDate, int? months) =>
        Compute(invoiceDate, months, Common.ShopClock.Today);

    /// <summary>The verdict on a given day. A call register entry asks this about the day the call
    /// came in rather than about today: a machine that was covered when the customer rang last spring
    /// was an in-warranty call, whatever its warranty says now.</summary>
    public static (string Status, DateTime? Expiry) Compute(DateTime? invoiceDate, int? months, DateTime asOf)
    {
        if (invoiceDate is not { } inv || months is not { } m || m <= 0) return (Unknown, null);

        // Whole months elapsed, matching the legacy dialog: the anniversary of the invoice is the first
        // day OUT, not the last day IN.
        var day = asOf.Date;
        var elapsed = ((day.Year - inv.Year) * 12) + (day.Month - inv.Month);
        if (day.Day < inv.Day) elapsed--;
        return (elapsed < m ? In : Out, inv.AddMonths(m));
    }
}
