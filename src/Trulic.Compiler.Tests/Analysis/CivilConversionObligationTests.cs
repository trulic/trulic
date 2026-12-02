using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The claim of #797: a rule that converts a civil label upward to the
/// timeline owes a <c>verify</c> row for each daylight-saving rejection it can
/// produce, and <c>TRULIC3002</c> names a kind that has none (ADR-0029).
/// <para>
/// This is what makes the model stronger than a runtime disambiguation option.
/// A library returns a value the caller may ignore and a test suite need never
/// exercise. Contract Rejection Obligations
/// (<c>docs/language-reference.md</c> §6.6.1, which also says what the
/// toolchain does with an unmet one) ask the author for a real gap label and a
/// real overlap label, and for the answer each one gives.
/// </para>
/// <para>
/// The obligation machinery keys on the rejection kinds a body can PRODUCE,
/// and a <c>.at(zone)</c> site is not a <c>reject</c> statement — so nothing
/// here is inherited from the existing mechanism.
/// <see cref="TheObligation_IsCarriedByTheDeclaredKinds"/> is the mutation
/// this file exists for: it fails on a declaration that has stopped naming a
/// kind, so a kind quietly dropped from the intrinsic's contract cannot pass.
/// </para>
/// <para>
/// Every fixture names its zone. None reads the machine zone, so none of these
/// answers moves with <c>TZ</c>.
/// </para>
/// </summary>
public class CivilConversionObligationTests
{
    private const string Gap = "2026-03-29T02:30:00";
    private const string Overlap = "2026-10-25T02:30:00";
    private const string Ordinary = "2026-06-11T02:30:00";
    private const string Stockholm = "Europe/Stockholm";

    /// <summary>
    /// A rule that converts upward, with the rows named by
    /// <paramref name="rows"/> present. The happy row is always there, so the
    /// only obligation a case can be missing is a rejection one.
    /// </summary>
    private static string Converting(params string[] rows)
    {
        var body = string.Join(
            "\n",
            rows.Select(r => "    " + r).Prepend(
                $"    (LocalDateTime(\"{Ordinary}\"), Zone.Of(\"{Stockholm}\")) "
                + "== Instant(\"2026-06-11T00:30:00Z\")"));
        return "module Test.Billing\n"
            + "pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant\n"
            + "  rejects DaylightSavingFault\n"
            + "  verify \"a label a zone names one instant for\" {\n"
            + body + "\n"
            + "  }\n"
            + "{\n"
            + "  return local.at(zone);\n"
            + "}\n";
    }

    private static string SkippedRow =>
        $"(LocalDateTime(\"{Gap}\"), Zone.Of(\"{Stockholm}\")) rejects DaylightSavingFault.SkippedByDaylightSaving";

    private static string AmbiguousRow =>
        $"(LocalDateTime(\"{Overlap}\"), Zone.Of(\"{Stockholm}\")) rejects DaylightSavingFault.AmbiguousByDaylightSaving";

    private static IReadOnlyList<Diagnostic> Check(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static List<Diagnostic> Errors(string source) =>
        Check(source).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    private static string Describe(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Severity}: {d.Message}"));

    // -----------------------------------------------------------------------
    // The claim
    // -----------------------------------------------------------------------

    /// <summary>
    /// No row produces the gap rejection, so the contract is undemonstrated
    /// and the obligation fires naming the kind.
    /// </summary>
    [Fact]
    public void AConvertingRule_WithNoRowForASkippedLabel_OwesOne()
    {
        var diagnostics = Check(Converting(AmbiguousRow));

        var owed = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("SkippedByDaylightSaving", owed.Message, System.StringComparison.Ordinal);
    }

    /// <summary>The overlap half of the same claim.</summary>
    [Fact]
    public void AConvertingRule_WithNoRowForAnAmbiguousLabel_OwesOne()
    {
        var diagnostics = Check(Converting(SkippedRow));

        var owed = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("AmbiguousByDaylightSaving", owed.Message, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// Neither row present: BOTH kinds are owed, and each is named once. An
    /// existence assertion would pass with one kind mis-reported as the other,
    /// so the count and both names are asserted.
    /// </summary>
    [Fact]
    public void AConvertingRule_WithNeitherRow_OwesBothKinds()
    {
        var owed = Check(Converting())
            .Where(d => d.Code == DiagnosticCodes.MissingRejectionVerification)
            .ToList();

        Assert.Equal(2, owed.Count);
        Assert.Single(owed, d => d.Message.Contains(
            "SkippedByDaylightSaving", System.StringComparison.Ordinal));
        Assert.Single(owed, d => d.Message.Contains(
            "AmbiguousByDaylightSaving", System.StringComparison.Ordinal));
        Assert.All(owed, d => Assert.Equal(
            "Line 8, column 10. This call can reject with `DaylightSavingFault`. A parameter or other input can carry any value of its type. `Zone.Utc` and `Zone.FixedOffset(hours, minutes)` rule out both kinds.",
            d.Help));
    }

    /// <summary>
    /// The mutation this file exists for. The kinds the obligation demands are
    /// read from the intrinsic's own contract, so a kind dropped from that
    /// declaration stops being demanded — and this fails when it is.
    /// <para>
    /// It reads the DECLARATION and the assertions above read the pipeline, so
    /// the two sides come from different places.
    /// </para>
    /// </summary>
    [Fact]
    public void TheObligation_IsCarriedByTheDeclaredKinds()
    {
        var conversion = TemporalMembers.Of("LocalDateTime", "at");

        Assert.NotNull(conversion);
        Assert.Equal("DaylightSavingFault", conversion!.Value.Rejects);
        Assert.Equal(
            ["AmbiguousByDaylightSaving", "SkippedByDaylightSaving"],
            TemporalMembers.RejectionKindsOf("LocalDateTime", "at")
                .OrderBy(k => k, System.StringComparer.Ordinal)
                .ToArray());
    }

    /// <summary>
    /// The two total alternatives declare no channel, so nothing about them can
    /// owe a row. Stated here beside the rejecting row, because "which members
    /// reject" is the fact the whole file rests on.
    /// </summary>
    [Theory]
    [InlineData("atEarlier")]
    [InlineData("atLater")]
    public void ATotalConversion_DeclaresNoChannel(string member)
    {
        Assert.Null(TemporalMembers.Of("LocalDateTime", member)!.Value.Rejects);
        Assert.Empty(TemporalMembers.RejectionKindsOf("LocalDateTime", member));
    }

    // -----------------------------------------------------------------------
    // The silence corpus — legal programs the rule must stay quiet on
    // -----------------------------------------------------------------------

    /// <summary>Both rows present: the contract is demonstrated, and nothing
    /// is owed.</summary>
    [Fact]
    public void AConvertingRule_WithBothRows_IsSilent()
    {
        var diagnostics = Check(Converting(SkippedRow, AmbiguousRow));

        Assert.DoesNotContain(
            diagnostics,
            d => d.Code is DiagnosticCodes.MissingRejectionVerification
                or DiagnosticCodes.DeadContractMember
                or DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.True(
            diagnostics.All(d => d.Severity != DiagnosticSeverity.Error),
            "a demonstrated conversion reported errors:\n" + Describe(diagnostics));
    }

    /// <summary>
    /// A conversion with no contract at all is refused before any obligation is
    /// counted — the rejection reaches the caller and the signature does not say
    /// so.
    /// </summary>
    [Fact]
    public void AConvertingRule_WithNoContract_IsRefused()
    {
        var source = "module Test.Billing\n"
            + "pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant\n"
            + "  verify \"a label a zone names one instant for\" {\n"
            + $"    (LocalDateTime(\"{Ordinary}\"), Zone.Of(\"{Stockholm}\")) "
            + "== Instant(\"2026-06-11T00:30:00Z\")\n"
            + "  }\n"
            + "{\n"
            + "  return local.at(zone);\n"
            + "}\n";

        Assert.Contains(
            Check(source), d => d.Code == DiagnosticCodes.UnhandledRejection);
    }

    /// <summary>
    /// The two TOTAL alternatives owe nothing. An author who states a policy
    /// needs no contract, which is the whole point of their existing.
    /// </summary>
    [Theory]
    [InlineData("atEarlier")]
    [InlineData("atLater")]
    public void ATotalConversion_NeedsNoContract(string member)
    {
        var source = "module Test.Billing\n"
            + "pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant\n"
            + "  verify \"a stated policy answers for every label\" {\n"
            + $"    (LocalDateTime(\"{Ordinary}\"), Zone.Of(\"{Stockholm}\")) "
            + "== Instant(\"2026-06-11T00:30:00Z\")\n"
            + "  }\n"
            + "{\n"
            + $"  return local.{member}(zone);\n"
            + "}\n";

        var errors = Errors(source);
        Assert.True(errors.Count == 0, $"`.{member}` reported errors:\n" + Describe(errors));
        Assert.DoesNotContain(
            Check(source), d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }
}
