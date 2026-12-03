using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PSR.Service.Api.Common;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;
using PSR.Service.Api.MachineTests;
using PSR.Service.Api.Stock;
using Xunit;

namespace PSR.Service.Tests;

/// <summary>Pins the service dashboard's figures and the warranty a call is counted under, and makes
/// the MySQL provider translate the two reads behind them.
///
/// The arithmetic is where a wrong answer looks right: a call closed a minute after midnight counted in
/// the wrong week, a backlog measured at "now" when the office asked about last week, or a machine
/// counted out of warranty because it has expired since the customer rang. The queries fail only in
/// production otherwise — see <see cref="FieldCallTatTests"/>.</summary>
public class FieldCallDashboardTests
{
    private static AppDbContext NewContext() => new DesignTimeDbContextFactory().CreateDbContext([]);

    public FieldCallDashboardTests() => ShopClock.Configure(5.5);

    private static string Where(string sql)
    {
        var start = sql.IndexOf("WHERE", StringComparison.Ordinal);
        if (start < 0) return "";
        var end = sql.IndexOf("ORDER BY", start, StringComparison.Ordinal);
        return end < 0 ? sql[start..] : sql[start..end];
    }

    // The week of 23-28 Nov 2026, read on 2 Dec, at the shop's +5:30.
    private static readonly DateTime Now = new(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DashboardWindow Week =
        FieldCallDashboard.Window(new DateTime(2026, 11, 23), new DateTime(2026, 11, 28), Now);

    private static FieldCallDashboardRow Call(
        DateTime received, DateTime? completedAt = null, bool attended = false,
        DateTime? createdAt = null, FieldCallStatus? status = null, string callNo = "CAL00001") =>
        new(1, 7, callNo, "336112600001", received,
            createdAt ?? DateTime.SpecifyKind(received.Date.AddHours(4), DateTimeKind.Utc),
            completedAt,
            status ?? (completedAt is null ? FieldCallStatus.Incomplete : FieldCallStatus.Complete),
            attended);

    private static MachineTestDto Factory(DateTime? invoiceDate, int? months) =>
        new("PSR-300", "336112600001", "m_ser_no", "Machine", invoiceDate, "Dealer A", null,
            WarrantyVerdict.Unknown, null, months, months is null ? null : "dealer", [],
            months is null ? null : 1, months is null ? null : "Dealer A",
            months is null ? DealerMatchKind.None : DealerMatchKind.Exact, []);

    // ---------------------------------------------------------------- the window

    [Fact]
    public void A_range_that_has_ended_is_measured_at_the_end_of_its_last_day()
    {
        // Midnight at the end of the 28th, shop time, is 18:30 UTC on the 28th.
        Week.AsOfUtc.Should().Be(new DateTime(2026, 11, 28, 18, 30, 0));
        Week.AsOfDay.Should().Be(new DateTime(2026, 11, 28));
    }

    [Fact]
    public void A_range_still_running_is_measured_now()
    {
        var thisWeek = FieldCallDashboard.Window(new DateTime(2026, 11, 30), new DateTime(2026, 12, 5), Now);
        thisWeek.AsOfUtc.Should().Be(Now);
        thisWeek.AsOfDay.Should().Be(new DateTime(2026, 12, 2));

        var noEnd = FieldCallDashboard.Window(null, null, Now);
        noEnd.AsOfUtc.Should().Be(Now);
        noEnd.From.Should().BeNull();
        noEnd.To.Should().BeNull();
    }

    // ---------------------------------------------------------------- the counts

    [Fact]
    public void Received_is_the_received_day_inside_the_range()
    {
        FieldCallDashboard.Classify(Call(new DateTime(2026, 11, 23)), Week, 7).Received.Should().BeTrue();
        FieldCallDashboard.Classify(Call(new DateTime(2026, 11, 28)), Week, 7).Received.Should().BeTrue();
        FieldCallDashboard.Classify(Call(new DateTime(2026, 11, 22)), Week, 7).Received.Should().BeFalse();
        FieldCallDashboard.Classify(Call(new DateTime(2026, 11, 29)), Week, 7).Received.Should().BeFalse();
    }

    [Fact]
    public void Completed_is_the_completion_moment_on_the_shop_clock()
    {
        // 18:29 UTC on the 28th is 23:59 on the 28th here; 18:30 is midnight, which is the 29th.
        var lastMinute = Call(new DateTime(2026, 11, 20), completedAt: new DateTime(2026, 11, 28, 18, 29, 0));
        var nextDay = Call(new DateTime(2026, 11, 20), completedAt: new DateTime(2026, 11, 28, 18, 30, 0));

        FieldCallDashboard.Classify(lastMinute, Week, 7).Completed.Should().BeTrue();
        FieldCallDashboard.Classify(nextDay, Week, 7).Completed.Should().BeFalse();
    }

    [Fact]
    public void Turnaround_is_measured_on_calls_closed_in_the_range_whenever_they_came_in()
    {
        // Came in the week before, closed in this one: this week's closure, and its turnaround counts.
        var created = new DateTime(2026, 11, 21, 4, 0, 0);
        var flags = FieldCallDashboard.Classify(
            Call(new DateTime(2026, 11, 21), completedAt: created.AddHours(72), createdAt: created), Week, 7);

        flags.Received.Should().BeFalse();
        flags.Completed.Should().BeTrue();
        flags.TatHours.Should().Be(72);
    }

    [Fact]
    public void Pending_is_the_backlog_at_the_end_of_the_range_not_today()
    {
        // Open at the end of the 28th and closed on the 1st: pending in that week, though closed now.
        var closedLater = Call(new DateTime(2026, 11, 10), completedAt: new DateTime(2026, 12, 1, 6, 0, 0));
        // Closed inside the week: not pending at its end.
        var closedInWeek = Call(new DateTime(2026, 11, 10), completedAt: new DateTime(2026, 11, 25, 6, 0, 0));
        // Still open, but came in after the week: not that week's backlog.
        var cameInAfter = Call(new DateTime(2026, 11, 30));
        // Still open, and came in long before the range started: the backlog is not bounded by From.
        var old = Call(new DateTime(2026, 10, 1));

        FieldCallDashboard.Classify(closedLater, Week, 7).Pending.Should().BeTrue();
        FieldCallDashboard.Classify(closedInWeek, Week, 7).Pending.Should().BeFalse();
        FieldCallDashboard.Classify(cameInAfter, Week, 7).Pending.Should().BeFalse();
        FieldCallDashboard.Classify(old, Week, 7).Pending.Should().BeTrue();
    }

    [Fact]
    public void A_complete_call_with_no_completion_stamp_is_neither_pending_nor_closed_in_the_range()
    {
        var flags = FieldCallDashboard.Classify(
            Call(new DateTime(2026, 11, 24), status: FieldCallStatus.Complete), Week, 7);

        flags.Pending.Should().BeFalse();
        flags.Completed.Should().BeFalse();
        flags.TatHours.Should().BeNull();
    }

    [Fact]
    public void Critical_is_pending_and_older_than_the_threshold_at_the_as_of_moment()
    {
        // Logged eight days before the end of the 28th, and six days before it.
        var eightDays = Call(new DateTime(2026, 11, 20), createdAt: Week.AsOfUtc.AddDays(-8));
        var sixDays = Call(new DateTime(2026, 11, 22), createdAt: Week.AsOfUtc.AddDays(-6));

        FieldCallDashboard.Classify(eightDays, Week, 7).Critical.Should().BeTrue();
        FieldCallDashboard.Classify(sixDays, Week, 7).Critical.Should().BeFalse();
    }

    [Fact]
    public void Attended_is_what_the_query_worked_out()
    {
        FieldCallDashboard.Classify(Call(new DateTime(2026, 10, 1), attended: true), Week, 7)
            .Attended.Should().BeTrue();
        FieldCallDashboard.Classify(Call(new DateTime(2026, 10, 1)), Week, 7)
            .Attended.Should().BeFalse();
    }

    [Fact]
    public void A_cell_carries_turnaround_as_a_total_and_a_count_so_cells_can_be_added()
    {
        var created = new DateTime(2026, 11, 23, 4, 0, 0);
        var fast = Call(new DateTime(2026, 11, 23), completedAt: created.AddHours(5), createdAt: created, callNo: "CAL00010");
        var slow = Call(new DateTime(2026, 11, 23), completedAt: created.AddHours(40), createdAt: created, callNo: "CAL00011");
        var open = Call(new DateTime(2026, 11, 24));

        var cell = FieldCallDashboard.Cell(7, "Anjali", CallWarranty.In,
            new[] { fast, slow, open }.Select(r => (r, FieldCallDashboard.Classify(r, Week, 7))).ToList());

        cell.Received.Should().Be(3);
        cell.Completed.Should().Be(2);
        cell.Pending.Should().Be(1);
        cell.TatCount.Should().Be(2);
        cell.TatHours.Should().Be(45);
        cell.FastestCallNo.Should().Be("CAL00010");
        cell.FastestHours.Should().Be(5);
        cell.SlowestCallNo.Should().Be("CAL00011");
        cell.SlowestHours.Should().Be(40);
    }

    [Fact]
    public void A_cell_with_nothing_closed_has_no_extremes()
    {
        var cell = FieldCallDashboard.Cell(7, "Anjali", CallWarranty.Out,
            [(Call(new DateTime(2026, 11, 24)), FieldCallDashboard.Classify(Call(new DateTime(2026, 11, 24)), Week, 7))]);

        cell.TatCount.Should().Be(0);
        cell.TatHours.Should().Be(0);
        cell.FastestHours.Should().BeNull();
        cell.SlowestCallNo.Should().BeNull();
    }

    // ---------------------------------------------------------------- warranty

    [Fact]
    public void The_warranty_term_is_read_on_the_day_asked_about()
    {
        var invoiced = new DateTime(2025, 1, 15);

        WarrantyVerdict.Compute(invoiced, 12, new DateTime(2026, 1, 14)).Status.Should().Be(WarrantyVerdict.In);
        // The anniversary is the first day out.
        WarrantyVerdict.Compute(invoiced, 12, new DateTime(2026, 1, 15)).Status.Should().Be(WarrantyVerdict.Out);
    }

    [Fact]
    public void The_technicians_verdict_on_a_visit_settles_the_call()
    {
        var expired = Factory(new DateTime(2020, 1, 1), 12);

        FieldCallWarranty.Decide(FieldWarrantyStatus.In, expired, new DateTime(2026, 11, 24))
            .Should().Be(CallWarranty.In, "the machine in front of the technician is the authority");
        FieldCallWarranty.Decide(FieldWarrantyStatus.Out, Factory(new DateTime(2026, 6, 1), 24), new DateTime(2026, 11, 24))
            .Should().Be(CallWarranty.Out);
    }

    [Fact]
    public void Without_a_visit_verdict_the_factory_record_decides_as_of_the_day_the_call_came_in()
    {
        // Invoiced Dec 2024 on a 24-month term: covered when the call came in, expired by now.
        var record = Factory(new DateTime(2024, 12, 10), 24);

        FieldCallWarranty.Decide(null, record, new DateTime(2026, 11, 24)).Should().Be(CallWarranty.In);
        FieldCallWarranty.Decide(FieldWarrantyStatus.Unknown, record, new DateTime(2026, 11, 24))
            .Should().Be(CallWarranty.In, "a visit that could not tell is no verdict");
        FieldCallWarranty.Decide(null, record, new DateTime(2026, 12, 10)).Should().Be(CallWarranty.Out);
    }

    [Fact]
    public void A_call_nothing_can_settle_is_unknown_never_out()
    {
        FieldCallWarranty.Decide(null, null, new DateTime(2026, 11, 24)).Should().Be(CallWarranty.Unknown);
        // A factory record whose customer matched no dealer has no term to read.
        FieldCallWarranty.Decide(null, Factory(new DateTime(2026, 6, 1), null), new DateTime(2026, 11, 24))
            .Should().Be(CallWarranty.Unknown);
        FieldCallWarranty.Decide(null, Factory(null, 24), new DateTime(2026, 11, 24))
            .Should().Be(CallWarranty.Unknown);
    }

    // ---------------------------------------------------------------- the reads

    [Fact]
    public void The_dashboard_read_translates_and_counts_service_calls_only()
    {
        using var db = NewContext();

        var sql = FieldCallsEndpoints.DashboardQuery(db, null, Week, 20_000).ToQueryString();
        var where = Where(sql);

        where.Should().Contain("`call_type` = 'ServiceCall'");
        where.Should().Contain("`call_received_date`");
        where.Should().Contain("`completed_at`");
        where.Should().Contain("field_call_attendances", "a later day in the log counts as attended");
        where.Should().NotContain("`engineer_id`", "a manager's read is not narrowed to one engineer");
        sql.Should().Contain("ORDER BY");
        sql.Should().Contain("LIMIT");
    }

    [Fact]
    public void The_dashboard_read_without_a_range_still_translates_and_scopes_to_the_engineer()
    {
        using var db = NewContext();

        var sql = FieldCallsEndpoints.DashboardQuery(
            db, 7, FieldCallDashboard.Window(null, null, Now), 20_000).ToQueryString();

        Where(sql).Should().Contain("`engineer_id`");
        Where(sql).Should().Contain("`call_type` = 'ServiceCall'");
    }

    [Fact]
    public void The_visit_verdict_read_translates()
    {
        using var db = NewContext();

        var sql = FieldCallWarranty.VisitVerdictQuery(db, [1, 2, 3]).ToQueryString();

        Where(sql).Should().Contain("`field_call_id`");
        Where(sql).Should().Contain("'In'");
        Where(sql).Should().Contain("'Out'");
    }
}
