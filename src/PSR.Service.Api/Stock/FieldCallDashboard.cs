using PSR.Service.Api.Common;
using PSR.Service.Api.Data.Entities;

namespace PSR.Service.Api.Stock;

/// <summary>The period a dashboard reads, said every way its figures need it.
///
/// <paramref name="From"/> and <paramref name="To"/> are shop days, for the two columns that are days
/// (received and attended). <paramref name="FromUtc"/> and <paramref name="ToUtcExclusive"/> are the
/// same days as instants, for the completion stamp, which is a moment. <paramref name="AsOfUtc"/> is
/// the moment "pending" and "critical" are measured at: the end of the last day in the range, or now
/// if that is still to come. <paramref name="AsOfDay"/> is that moment's day, to print.</summary>
internal record DashboardWindow(
    DateTime? From, DateTime? To, DateTime? FromUtc, DateTime? ToUtcExclusive,
    DateTime AsOfUtc, DateTime AsOfDay);

/// <summary>One service call reduced to what the dashboard counts. <paramref name="AttendedInRange"/>
/// is worked out by the query, because the day log it reads is a table of its own.</summary>
internal record FieldCallDashboardRow(
    long Id, long EngineerId, string CallNo, string? MachineSerial,
    DateTime CallReceivedDate, DateTime CreatedAt, DateTime? CompletedAt,
    FieldCallStatus CallStatus, bool AttendedInRange);

/// <summary>Which of the dashboard's counts one call falls into. A call can be in several at once —
/// received on the Monday, attended on the Tuesday and closed on the Friday is one call in three of
/// them — and in none of the others.</summary>
internal record DashboardFlags(
    bool Received, bool Attended, bool Completed, bool Pending, bool Critical, double? TatHours);

/// <summary>The service dashboard's arithmetic, apart from the endpoint, for the reason
/// <see cref="FieldCallTat"/> is: these are the figures somebody will read out in a meeting, so they
/// should be functions a test can pin. Nothing here reads a clock or a database.
///
/// The counts, for a date range:
/// - Received: service calls that came in on a day in the range.
/// - Attended: service calls an engineer stood at on a day in the range, by the first-attended day or
///   any later day in the call's day log.
/// - Completed: service calls marked complete at a moment inside the range, whenever they came in. This
///   is also the set turnaround is measured over — "this week's turnaround" is how long this week's
///   closures took. Measured over the calls RECEIVED this week instead, it would count only the ones
///   quick enough to have closed already, and the slow ones would never be in anybody's week.
/// - Pending: the backlog at the end of the range. Every service call received by then and not complete
///   by then, however long ago it came in — which is why it is not bounded by the start of the range.
/// - Critical: the pending calls that had been open longer than the threshold at that same moment.</summary>
internal static class FieldCallDashboard
{
    /// <summary>The window for a range picked on the page, read against <paramref name="nowUtc"/>.
    /// Either end may be missing: no start reads from the first call, no end reads up to now.</summary>
    public static DashboardWindow Window(DateTime? from, DateTime? to, DateTime nowUtc)
    {
        var f = ShopClock.BusinessDate(from);
        var t = ShopClock.BusinessDate(to);
        var (fromUtc, toUtc) = ShopClock.UtcWindow(from, to);
        // A range ending today or later is measured now: the end of a day that has not finished yet
        // would count every call due to close this afternoon as already closed.
        var ended = toUtc is { } end && end <= nowUtc;
        return new DashboardWindow(
            f, t, fromUtc, toUtc,
            ended ? toUtc!.Value : nowUtc,
            ended ? t!.Value : ShopClock.BusinessDate(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)));
    }

    /// <summary>Which counts one call is in. See the class remarks for what each one means.</summary>
    public static DashboardFlags Classify(FieldCallDashboardRow r, DashboardWindow w, int criticalDays)
    {
        var received = (w.From is null || r.CallReceivedDate.Date >= w.From)
                       && (w.To is null || r.CallReceivedDate.Date <= w.To);

        var completed = r.CompletedAt is { } done
                        && (w.FromUtc is null || done >= w.FromUtc)
                        && (w.ToUtcExclusive is null || done < w.ToUtcExclusive);

        // Open at the as-of moment: still open now, or closed only after it. A call marked Complete
        // with no stamp is complete and nothing more can be said about when, so it is not counted as
        // pending at any moment — the same reason it is left out of every turnaround.
        var pending = (w.To is null || r.CallReceivedDate.Date <= w.To)
                      && (r.CallStatus == FieldCallStatus.Incomplete
                          || (r.CompletedAt is { } closed && closed >= w.AsOfUtc));

        var critical = pending && r.CreatedAt < FieldCallTat.Cutoff(w.AsOfUtc, criticalDays);

        return new DashboardFlags(
            received, r.AttendedInRange, completed, pending, critical,
            completed ? FieldCallTat.Hours(r.CreatedAt, r.CompletedAt!.Value) : null);
    }

    /// <summary>One engineer's calls of one warranty kind, summed. The client adds cells together for
    /// whichever engineers and warranty kinds are picked, which is why turnaround travels as a total and
    /// a count rather than as an average: averages do not add, totals do.</summary>
    public static FieldCallDashboardCell Cell(
        long engineerId, string engineerName, string warranty,
        IReadOnlyCollection<(FieldCallDashboardRow Row, DashboardFlags Flags)> calls)
    {
        var measured = calls
            .Where(c => c.Flags.TatHours is not null)
            .Select(c => (c.Row.CallNo, Hours: c.Flags.TatHours!.Value))
            .ToList();
        var fastest = measured.Count == 0 ? default : measured.MinBy(m => m.Hours);
        var slowest = measured.Count == 0 ? default : measured.MaxBy(m => m.Hours);

        return new FieldCallDashboardCell(
            engineerId, engineerName, warranty,
            calls.Count(c => c.Flags.Received),
            calls.Count(c => c.Flags.Attended),
            calls.Count(c => c.Flags.Completed),
            calls.Count(c => c.Flags.Pending),
            calls.Count(c => c.Flags.Critical),
            measured.Count,
            Math.Round(measured.Sum(m => m.Hours), 1),
            measured.Count == 0 ? null : fastest.Hours,
            measured.Count == 0 ? null : fastest.CallNo,
            measured.Count == 0 ? null : slowest.Hours,
            measured.Count == 0 ? null : slowest.CallNo);
    }
}
