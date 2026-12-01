using FluentAssertions;
using PSR.Service.Api.Data.Entities;
using PSR.Service.Api.Reference;
using Xunit;

namespace PSR.Service.Tests;

/// <summary>The two rate cards. The list a caller gets follows their login, a bench job takes only
/// in-house charges, and the card names are read the same however a client spells them.</summary>
public class ServiceChargeKindTests
{
    [Theory]
    [InlineData("InHouse", ServiceChargeKind.InHouse)]
    [InlineData("in_house", ServiceChargeKind.InHouse)]
    [InlineData("in-house", ServiceChargeKind.InHouse)]
    [InlineData("INHOUSE", ServiceChargeKind.InHouse)]
    [InlineData("Field", ServiceChargeKind.Field)]
    [InlineData("field", ServiceChargeKind.Field)]
    public void Card_names_parse_whatever_the_spelling(string value, ServiceChargeKind expected)
    {
        ServiceChargeKinds.TryParse(value, out var kind).Should().BeTrue();
        kind.Should().Be(expected);
    }

    /// <summary>Refused, not defaulted: a typo must not quietly show someone the other card's prices.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("bench")]
    [InlineData("all")]
    [InlineData(null)]
    public void Anything_else_is_refused(string? value) =>
        ServiceChargeKinds.TryParse(value, out _).Should().BeFalse();

    [Fact]
    public void A_field_technician_is_shown_the_field_card() =>
        ServiceChargeKinds.DefaultFor(isFieldTechnician: true).Should().Be(ServiceChargeKind.Field);

    /// <summary>Everyone else, bench technicians included. They hold the same technician role, so
    /// only the account flag tells the two apart.</summary>
    [Fact]
    public void Everyone_else_is_shown_the_in_house_card() =>
        ServiceChargeKinds.DefaultFor(isFieldTechnician: false).Should().Be(ServiceChargeKind.InHouse);

    [Fact]
    public void A_bench_job_takes_an_in_house_charge() =>
        ServiceChargeKinds.RefuseOnBenchJob(new ServiceCharge { Name = "Calibration" }).Should().BeNull();

    /// <summary>Otherwise a bench repair would go onto the PI at the field price.</summary>
    [Fact]
    public void A_bench_job_refuses_a_field_charge() =>
        ServiceChargeKinds.RefuseOnBenchJob(new ServiceCharge { Name = "Calibration", Kind = ServiceChargeKind.Field })
            .Should().Contain("'Calibration'").And.Contain("field");

    /// <summary>The default every existing row and every old client's create falls back to.</summary>
    [Fact]
    public void A_new_charge_is_in_house_unless_told_otherwise() =>
        new ServiceCharge().Kind.Should().Be(ServiceChargeKind.InHouse);
}
