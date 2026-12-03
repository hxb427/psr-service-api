using FluentAssertions;
using PSR.Service.Api.Settings;
using Xunit;

namespace PSR.Service.Tests;

/// <summary>
/// What the office may call the two visit charges, and what it may charge for them.
///
/// The names are not decoration: the technician picks between the two charges by name, and the receipt
/// prints the name in the amount column's label. A blank one prints a figure with nothing to say what
/// it is for.
/// </summary>
public class FieldVisitChargeOptionsTests
{
    /// <summary>An older desktop build does not send the names at all. That must leave them as they
    /// are — not blank them, and not refuse a save that changed something else.</summary>
    [Fact]
    public void An_absent_name_is_left_alone()
    {
        FieldVisitChargeOptions.NormalizeName(null).Should().Be(((string?)null, (string?)null));
    }

    [Fact]
    public void A_name_is_trimmed()
    {
        FieldVisitChargeOptions.NormalizeName("  Additional machine charge ")
            .Should().Be(("Additional machine charge", (string?)null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_name_is_refused(string raw)
    {
        var (name, error) = FieldVisitChargeOptions.NormalizeName(raw);

        name.Should().BeNull();
        error.Should().Contain("needs a name");
    }

    [Fact]
    public void An_overlong_name_is_refused()
    {
        var (name, error) = FieldVisitChargeOptions.NormalizeName(
            new string('x', FieldVisitChargeOptions.MaxNameLength + 1));

        name.Should().BeNull();
        error.Should().Contain($"{FieldVisitChargeOptions.MaxNameLength}");
    }

    [Fact]
    public void A_name_at_the_limit_is_accepted()
    {
        var raw = new string('x', FieldVisitChargeOptions.MaxNameLength);

        FieldVisitChargeOptions.NormalizeName(raw).Should().Be((raw, (string?)null));
    }

    /// <summary>0 is in range — it is how the office says a charge is not offered.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(300, true)]
    [InlineData(100_000, true)]
    [InlineData(-1, false)]
    [InlineData(100_000.01, false)]
    public void Amounts_run_from_nil_to_the_cap(decimal amount, bool ok)
    {
        FieldVisitChargeOptions.AmountInRange(amount).Should().Be(ok);
    }

    /// <summary>The two seeded names differ, so an estate that renames neither cannot trip the
    /// same-name refusal on its first save.</summary>
    [Fact]
    public void The_default_names_differ()
    {
        FieldVisitChargeOptions.DefaultName1.Should()
            .NotBeEquivalentTo(FieldVisitChargeOptions.DefaultName2);
    }
}
