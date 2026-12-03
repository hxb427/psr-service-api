using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PSR.Service.Api.Auth;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;
using PSR.Service.Api.MachineTests;

namespace PSR.Service.Api.Stock;

/// <summary>The service dashboard on the field activity page: received, pending, the warranty split,
/// turnaround by warranty, and what each engineer got through, over a date range.
///
/// SERVICE CALLS ONLY. A sales call, a demo or a dealer visit is not service work and has no machine
/// under warranty, so counting them would put sales visits into "service pending". The other call
/// types stay in the register and in its own tab.
///
/// Answered as cells — one per engineer and warranty kind — rather than as the finished figures,
/// because the page narrows by both: the office ticks engineers in and out and picks In, Out or
/// Unknown, and each of those re-adds the cells on the spot instead of costing a request. Only a new
/// date range or alert threshold asks again.
///
/// A server read rather than something the page derives from the register it already holds, for the
/// reason <see cref="TatAsync"/> gives: the register is loaded newest first and capped, so the oldest
/// open calls — the backlog this dashboard exists to show — are the first to fall off it.</summary>
public static partial class FieldCallsEndpoints
{
    /// <summary>Scoped like the register: a caller without the manage roles gets their own calls
    /// whatever they asked for, because one engineer's figures are not another's to read.</summary>
    internal static async Task<Ok<FieldCallDashboardDto>> DashboardAsync(
        AppDbContext db, PasstestRepository passtest, ClaimsPrincipal user,
        DateTime? from, DateTime? to, int? criticalDays, CancellationToken ct)
    {
        user.TryGetUserId(out var uid);
        long? ownerOnly = StockRoles.CanViewFieldActivity(user) ? null : uid;

        var days = FieldCallTat.CriticalDays(criticalDays);
        // One reading of the clock for the whole answer, so the pending set, the critical cutoff and
        // the ages printed beside the alert rows all describe the same moment.
        var window = FieldCallDashboard.Window(from, to, DateTime.UtcNow);

        var rows = await DashboardQuery(db, ownerOnly, window, TatWindow).ToListAsync(ct);

        var (warranty, factoryDown) = await FieldCallWarranty.ResolveAsync(
            db, passtest,
            rows.Select(r => new FieldCallWarrantyKey(r.Id, r.MachineSerial, r.CallReceivedDate)).ToList(),
            ct);
        var names = await EngineerNamesAsync(db, rows.Select(r => r.EngineerId), ct);

        var classified = rows
            .Select(r => (Row: r,
                          Warranty: warranty.GetValueOrDefault(r.Id, CallWarranty.Unknown),
                          Flags: FieldCallDashboard.Classify(r, window, days)))
            .ToList();

        var cells = classified
            .GroupBy(c => (c.Row.EngineerId, c.Warranty))
            .Select(g => FieldCallDashboard.Cell(
                g.Key.EngineerId, names.GetValueOrDefault(g.Key.EngineerId, $"#{g.Key.EngineerId}"),
                g.Key.Warranty, g.Select(c => (c.Row, c.Flags)).ToList()))
            .OrderBy(c => c.EngineerName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Warranty, StringComparer.Ordinal)
            .ToList();

        // The alert rows as whole calls, because the office reading them is about to ring the customer
        // and the number to ring is on the record. Picked out of the rows already classified, so the
        // list and the count beside it are the same calls; only the cap separates them.
        var criticalIds = classified
            .Where(c => c.Flags.Critical)
            .OrderBy(c => c.Row.CreatedAt)
            .Take(CriticalListLimit)
            .Select(c => c.Row.Id)
            .ToList();
        var criticalCalls = criticalIds.Count == 0
            ? []
            : await db.FieldCalls.AsNoTracking().Where(c => criticalIds.Contains(c.Id)).ToListAsync(ct);
        var alerts = criticalCalls
            .OrderBy(c => c.CreatedAt)
            .Select(c => new FieldCallCriticalRow(
                FieldCallTat.DaysOpen(c.CreatedAt, window.AsOfUtc),
                ToDto(c, names.GetValueOrDefault(c.EngineerId),
                    warranty: warranty.GetValueOrDefault(c.Id, CallWarranty.Unknown))))
            .ToList();

        return TypedResults.Ok(new FieldCallDashboardDto(
            window.From, window.To, window.AsOfDay, days, cells, alerts,
            rows.Count >= TatWindow, factoryDown));
    }

    /// <summary>Every service call the dashboard's range can count, as the few columns it counts with.
    ///
    /// A call is read if it is in ANY of the counts — received in the range, closed in it, attended in
    /// it, or still pending at the end of it — so one read serves all of them and they cannot disagree
    /// about which calls exist. <see cref="FieldCallDashboard.Classify"/> then says which counts each
    /// one is in; the same tests are repeated there rather than trusted from here, so the arithmetic
    /// can be pinned without a database.
    ///
    /// Newest first, so a window that does bite keeps the recent calls; it says so when it does.
    ///
    /// Internal so a test can make the provider translate it: an enum compared through its string
    /// conversion, nullable bounds that EF must drop or keep by their values, and a correlated
    /// EXISTS over the day log are each translated at run time and nowhere earlier.</summary>
    internal static IQueryable<FieldCallDashboardRow> DashboardQuery(
        AppDbContext db, long? engineerId, DashboardWindow w, int take)
    {
        var f = w.From;
        var t = w.To;
        var fromUtc = w.FromUtc;
        var toUtc = w.ToUtcExclusive;
        var asOf = w.AsOfUtc;

        var q = db.FieldCalls.AsNoTracking().Where(c => c.CallType == FieldCallType.ServiceCall);
        if (engineerId is { } eid) q = q.Where(c => c.EngineerId == eid);

        return q
            .Select(c => new
            {
                Call = c,
                // The first attended day, or any later day in the log. Both, because the first day
                // keeps its own column and is not always repeated in the log for calls attended before
                // the log existed.
                Attended = (c.AttendedDate != null
                            && (f == null || c.AttendedDate >= f)
                            && (t == null || c.AttendedDate <= t))
                           || db.FieldCallAttendances.Any(a => a.FieldCallId == c.Id
                                                               && (f == null || a.AttendedDate >= f)
                                                               && (t == null || a.AttendedDate <= t)),
            })
            .Where(x =>
                // received in the range
                ((f == null || x.Call.CallReceivedDate >= f) && (t == null || x.Call.CallReceivedDate <= t))
                // closed in it
                || (x.Call.CompletedAt != null
                    && (fromUtc == null || x.Call.CompletedAt >= fromUtc)
                    && (toUtc == null || x.Call.CompletedAt < toUtc))
                // still pending at the end of it
                || ((t == null || x.Call.CallReceivedDate <= t)
                    && (x.Call.CallStatus == FieldCallStatus.Incomplete || x.Call.CompletedAt >= asOf))
                // attended in it
                || x.Attended)
            .OrderByDescending(x => x.Call.Id)
            .Select(x => new FieldCallDashboardRow(
                x.Call.Id, x.Call.EngineerId, x.Call.CallNo, x.Call.MachineSerial,
                x.Call.CallReceivedDate, x.Call.CreatedAt, x.Call.CompletedAt,
                x.Call.CallStatus, x.Attended))
            .Take(take);
    }
}
