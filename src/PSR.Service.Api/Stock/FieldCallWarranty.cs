using Microsoft.EntityFrameworkCore;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;
using PSR.Service.Api.MachineTests;

namespace PSR.Service.Api.Stock;

/// <summary>A call's warranty as it goes over the wire. The same three words a field visit's own
/// <see cref="FieldWarrantyStatus"/> serialises to, so the office's warranty filter means one thing
/// on the visits tab and on the calls tab beside it.</summary>
public static class CallWarranty
{
    public const string In = "In";
    public const string Out = "Out";
    public const string Unknown = "Unknown";
}

/// <summary>What deciding one call's warranty needs: the call, the machine it names, and the day it
/// came in, which is the day the verdict is asked about.</summary>
internal record FieldCallWarrantyKey(long CallId, string? MachineSerial, DateTime ReceivedDate);

/// <summary>Whether a call was for a machine under warranty.
///
/// A call register entry has no warranty of its own, and none is added: the answer already exists in
/// two places, and asking the office to type it a third time would be asking for something the
/// database knows. In order:
///
/// 1. A field visit filed against the call that says In or Out. That is the technician's own verdict,
///    made standing at the machine — the phone offers the factory record's answer and lets them change
///    it, because the machine in front of them is the authority on what it is. The latest such visit
///    wins; a visit that said Unknown is no verdict and is passed over.
/// 2. Otherwise the factory record for the call's machine serial: the invoice date, and the warranty
///    term of the dealer the record's customer matches. Asked about the day the call came IN, not about
///    today — a machine that was covered when the customer rang last spring was an in-warranty call,
///    whatever its warranty says now.
/// 3. Otherwise Unknown: no serial on the call, no factory record for it, a customer that matches no
///    dealer or several, or a dealer with no term set.
///
/// Unknown is a real answer and is counted as one, never folded into Out: a dashboard that quietly
/// treated "could not tell" as "not covered" would report a warranty backlog smaller than it is.</summary>
internal static class FieldCallWarranty
{
    /// <summary>The rule above for one call, with the two lookups already done. Pure, so a test can pin
    /// the precedence without a database or a factory record.</summary>
    public static string Decide(FieldWarrantyStatus? visit, MachineTestDto? factory, DateTime receivedDate)
    {
        if (visit == FieldWarrantyStatus.In) return CallWarranty.In;
        if (visit == FieldWarrantyStatus.Out) return CallWarranty.Out;
        if (factory is null) return CallWarranty.Unknown;

        var (status, _) = WarrantyVerdict.Compute(factory.InvoiceDate, factory.WarrantyMonths, receivedDate);
        return status switch
        {
            WarrantyVerdict.In => CallWarranty.In,
            WarrantyVerdict.Out => CallWarranty.Out,
            _ => CallWarranty.Unknown,
        };
    }

    /// <summary>The verdict for every call given, keyed by call id.
    ///
    /// One read of the visits and one batched read of the factory records, for the whole list: this
    /// runs over a page of the register or every service call in a dashboard's range, and a lookup per
    /// row would be a round trip to another company's server per row. Only the calls the visits left
    /// undecided go to the factory record at all.
    ///
    /// <c>FactoryUnavailable</c> is true when some call needed the factory record and could not have
    /// it — passtest is not configured here, or did not answer. Those calls read Unknown, and the
    /// caller is told so it can say why rather than let the Unknown count look like the data's fault.</summary>
    public static async Task<(Dictionary<long, string> ByCall, bool FactoryUnavailable)> ResolveAsync(
        AppDbContext db, PasstestRepository passtest, IReadOnlyCollection<FieldCallWarrantyKey> calls,
        CancellationToken ct)
    {
        var byCall = new Dictionary<long, string>();
        if (calls.Count == 0) return (byCall, false);

        var visits = await VisitVerdictsAsync(db, calls.Select(c => c.CallId).Distinct().ToList(), ct);

        var undecided = calls
            .Where(c => !visits.ContainsKey(c.CallId) && !string.IsNullOrWhiteSpace(c.MachineSerial))
            .ToList();
        var factory = new SerialBatch(new Dictionary<string, MachineTestDto?>(StringComparer.OrdinalIgnoreCase), false);
        if (undecided.Count > 0)
        {
            var dealers = await DealerWarrantyMatcher.LoadAsync(db, null, ct);
            factory = await passtest.FindLatestBySerialsAsync(undecided.Select(c => c.MachineSerial!), dealers, ct);
        }

        foreach (var call in calls)
        {
            FieldWarrantyStatus? visit = visits.TryGetValue(call.CallId, out var v) ? v : null;
            var record = call.MachineSerial is { } sn && factory.Found.TryGetValue(sn.Trim(), out var f) ? f : null;
            byCall[call.CallId] = Decide(visit, record, call.ReceivedDate);
        }
        return (byCall, factory.SourceDown);
    }

    /// <summary>The latest In-or-Out verdict a visit gave each call, for the calls that have one.
    /// Asked in slices, so a dashboard over a long range does not put thousands of ids into one
    /// statement.</summary>
    private static async Task<Dictionary<long, FieldWarrantyStatus>> VisitVerdictsAsync(
        AppDbContext db, List<long> callIds, CancellationToken ct)
    {
        var verdicts = new Dictionary<long, FieldWarrantyStatus>();
        foreach (var slice in callIds.Chunk(500))
        {
            var ids = slice.ToList();
            var rows = await VisitVerdictQuery(db, ids).ToListAsync(ct);
            foreach (var call in rows.GroupBy(r => r.CallId))
                verdicts[call.Key] = call.MaxBy(r => r.VisitId)!.Status;
        }
        return verdicts;
    }

    /// <summary>The visits that settle a call's warranty. Internal so a test can make the provider
    /// translate it: a nullable enum stored as a string, compared and then unwrapped in a projection,
    /// is translated at run time and nowhere earlier.</summary>
    internal static IQueryable<VisitVerdictRow> VisitVerdictQuery(AppDbContext db, List<long> callIds) =>
        db.FieldServices.AsNoTracking()
            .Where(s => s.FieldCallId != null && callIds.Contains(s.FieldCallId.Value)
                        && (s.WarrantyStatus == FieldWarrantyStatus.In || s.WarrantyStatus == FieldWarrantyStatus.Out))
            .Select(s => new VisitVerdictRow(s.FieldCallId!.Value, s.Id, s.WarrantyStatus!.Value));
}

/// <summary>One visit's verdict on the call it was filed against.</summary>
internal record VisitVerdictRow(long CallId, long VisitId, FieldWarrantyStatus Status);
