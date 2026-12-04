using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;
using PSR.Service.Api.Reports;
using Xunit;

namespace PSR.Service.Tests;

/// <summary>The register export's Components column: the part lines on each job, read with the same
/// join-to-the-slice shape as the status dates (see ServiceRegisterStatusDateQueryTests for why).</summary>
public class ServiceRegisterComponentsTests
{
    private static AppDbContext NewContext() => new DesignTimeDbContextFactory().CreateDbContext([]);

    /// <summary>The export's own slice: filtered, newest first, capped.</summary>
    private static IQueryable<long> ExportIds(AppDbContext db) =>
        db.Services.AsNoTracking()
            .Where(s => !s.IsDeleted)
            .OrderByDescending(s => s.Id)
            .Take(10_000)
            .Select(s => s.Id);

    [Fact]
    public void Component_line_query_reaches_the_capped_slice_through_a_join_not_an_in_subquery()
    {
        using var db = NewContext();

        var sql = ReportsEndpoints.ComponentLineQuery(db, ExportIds(db)).ToQueryString();

        sql.Should().Contain("service_lines");
        sql.Should().Contain("parts");
        sql.Should().Contain("LIMIT");
        sql.Should().Contain("JOIN");
        sql.Should().NotContain("IN (SELECT");
    }

    [Fact]
    public void Component_line_query_leaves_service_charges_out()
    {
        using var db = NewContext();

        var sql = ReportsEndpoints.ComponentLineQuery(db, ExportIds(db)).ToQueryString();

        sql.Should().Contain("'Component'");
        sql.Should().Contain("'Replacement'");
        sql.Should().NotContain("'ServiceCharge'");
    }

    [Fact]
    public void A_fitted_component_reads_code_name_and_quantity()
    {
        var text = ReportsEndpoints.DescribeComponent(
            new ComponentLineRow(1, 10, ServiceLineType.Component, "PS1234", "Display board", null, 2, null));

        text.Should().Be("PS1234 Display board x2");
    }

    [Fact]
    public void A_serial_tracked_component_carries_the_fitted_serial()
    {
        var text = ReportsEndpoints.DescribeComponent(
            new ComponentLineRow(1, 10, ServiceLineType.Component, "PS1234", "Display board", null, 1, " DB0525001 "));

        text.Should().Be("PS1234 Display board x1 (SN: DB0525001)");
    }

    [Fact]
    public void A_replacement_is_marked_as_one()
    {
        var text = ReportsEndpoints.DescribeComponent(
            new ComponentLineRow(1, 10, ServiceLineType.Replacement, "PS9000", "Analyser", null, 1, "AN0525001"));

        text.Should().Be("Replacement: PS9000 Analyser x1 (SN: AN0525001)");
    }

    [Fact]
    public void A_line_whose_part_is_gone_falls_back_to_its_own_description()
    {
        var text = ReportsEndpoints.DescribeComponent(
            new ComponentLineRow(1, 10, ServiceLineType.Component, null, null, "Old keypad", 1, null));

        text.Should().Be("Old keypad x1");
    }
}
