using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PSR.Service.Api.Data;
using PSR.Service.Api.Stock;
using Xunit;

namespace PSR.Service.Tests;

/// <summary>A manual status change on a unit that is still on its way to a technician is refused.
///
/// The acknowledgement only goes through while the unit is ISSUED to that technician, so an edit on
/// the SN screen in between strands the issue: it sits in their pending list and every attempt to
/// acknowledge it is a 400. REQ01098 was stranded exactly that way - unit 120092514052 corrected to
/// RETURNED_TO_SC ten hours after it was issued to AKHIL - and needed a data repair to settle.</summary>
public class PendingIssueAckGuardTests
{
    private static AppDbContext NewContext()
    {
        // Never opened - query compilation only needs Pomelo's SQL generator.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql("Server=localhost;Database=none;Uid=none;Pwd=none;",
                      ServerVersion.Parse("8.0.36-mysql"))
            .Options;
        return new AppDbContext(options);
    }

    /// <summary>The guard runs on every manual change, so a query EF cannot translate would turn the
    /// whole SN screen into a 500. Compiled here, with the production query itself.</summary>
    [Fact]
    public void The_pending_issue_query_translates_to_sql()
    {
        using var db = NewContext();
        var sql = SerialService.PendingIssueAckQuery(db, 546).ToQueryString();

        sql.Should().Contain("stock_issue_serials");
        // "Not acknowledged" is the issue having no ack row, not the unit's status - a unit already
        // dragged off ISSUED is still stranded, and is the one most in need of the refusal.
        sql.Should().Contain("stock_issue_acks");
        sql.Should().NotContain("`status`");
    }

    [Fact]
    public void The_refusal_names_who_and_which_request_and_the_way_out()
    {
        var message = SerialService.PendingAckBlocked("120092514052",
            new PendingIssueAck(9621, "AKHIL", "REQ01098"));

        message.Should().Contain("120092514052").And.Contain("AKHIL").And.Contain("REQ01098");
        message.Should().Contain("acknowledge it from the phone first");
        message.Should().Contain("Missing if it never arrived");
    }

    /// <summary>A direct issue has no request, and a deleted user has no name. The message must
    /// still read as a sentence rather than print a blank or a dangling "on".</summary>
    [Fact]
    public void The_refusal_reads_without_a_request_or_a_name()
    {
        var message = SerialService.PendingAckBlocked("SN-1", new PendingIssueAck(1, null, null));

        message.Should().StartWith("SN-1 has been issued to the technician and is still waiting");
        message.Should().NotContain(" on ").And.NotContain("  ");
    }
}
