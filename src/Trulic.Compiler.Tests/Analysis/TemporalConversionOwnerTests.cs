using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// One owner answers "does this call site reject", and every consumer reads it
/// (#797, #798, ADR-0029).
/// <para>
/// The analyzers and the emitter need different KEYS for that answer — the
/// analyzers hold the AST they walked, the emitter runs over a rewritten tree
/// — and a second collector is the obvious way to supply the second key. It is
/// also how the two tiers come to disagree about one program: a site the
/// obligations count and the emitter does not wrap emits a bare
/// <c>Result</c> where a value belongs, and a site the emitter wraps and the
/// obligations miss ships an undemonstrated contract.
/// </para>
/// <para>
/// The SHAPE map is a genuinely separate walk and stays one, because it
/// answers a different question for every member in the table. So the pin here
/// is between the two walks that remain: every site whose shape is a rejecting
/// member's shape must also carry that member's channel, and every site
/// carrying a channel must have that member's shape.
/// </para>
/// </summary>
public class TemporalConversionOwnerTests
{
    [Theory]
    [InlineData("Date", "plus", "CalendarDuration.Days(1)", "Date")]
    [InlineData("Date", "plus", "CalendarDuration.Of(0, 0, 1)", "Date")]
    [InlineData("LocalDateTime", "plus", "CalendarDuration.Days(1)", "LocalDateTime")]
    [InlineData("LocalDateTime", "plus", "CalendarDuration.Of(0, 0, 1)", "LocalDateTime")]
    [InlineData("LocalDateTime", "at", "Zone.Utc", "Instant")]
    [InlineData("LocalDateTime", "at", "Zone.FixedOffset(2, 0)", "Instant")]
    public void ConstructorsThatRuleOutRejection_AreTotal(string receiver, string member, string argument, string result)
    {
        var (expected, shadow) = (receiver, member) switch
        {
            ("Date", _) => ("Date(\"2026-01-21\")", "CalendarDuration.Months(1)"),
            (_, "plus") => ("LocalDateTime(\"2026-01-21T12:00\")", "CalendarDuration.Months(1)"),
            _ => (argument == "Zone.Utc" ? "Instant(\"2026-01-20T12:00:00Z\")" : "Instant(\"2026-01-20T10:00:00Z\")",
                "Zone.Of(\"Europe/Stockholm\")"),
        };
        foreach (var (bindings, operand) in new[]
        {
            ("", argument),
            ($"let arg = {argument}; let saved = arg; let arg = {shadow};", "saved"),
        })
        {
            var source = $$"""
                module Test.Owner
                pure Op(subject: {{receiver}}): {{result}}
                  verify "one ordinary result" {
                    ({{Sample(receiver)}}) == {{expected}}
                  }
                {
                    {{bindings}}
                    return subject.{{member}}({{operand}});
                }
                """;
            var module = TrulicParser.Parse(source);
            Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
            var (_, _, shapes, rejections, _, _) = ScalarLiteralOperands.EmitMaps(module, [module]);
            Assert.Empty(rejections);
            Assert.Equal($"({TemporalMembers.Of(receiver, member)!.Value.Shape}).Value", Assert.Single(shapes).Value);
        }
    }

    [Theory]
    [InlineData("CalendarDuration.Months(0)")]
    [InlineData("CalendarDuration.Years(0)")]
    [InlineData("CalendarDuration.Of(0, 1, 0)")]
    [InlineData("CalendarDuration.Of(0, 1 - 1, 0)")]
    public void OtherSpanExpressions_KeepTheChannel(string argument)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Owner
            private pure Shift(day: Date): Date { return day.plus({{argument}}); }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics);
        Assert.Equal(DiagnosticCodes.UnhandledRejection, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(2, diagnostic.Location.Line);
        Assert.Contains("`CalendarDuration.Of(0, 0, days)`", diagnostic.Help, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ALaterBinding_CanRestoreTheDeclaredChannel()
    {
        var module = TrulicParser.Parse("""
            module Test.Owner
            private pure Shift(day: Date): Date {
              let span = CalendarDuration.Days(1);
              let span = CalendarDuration.Months(1);
              return day.plus(span);
            }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics);
        Assert.Equal(DiagnosticCodes.UnhandledRejection, diagnostic.Code);
        Assert.Equal(5, diagnostic.Location.Line);
    }

    [Theory]
    [InlineData("CalendarDuration.Days(1)", "span", false)]
    [InlineData("span", "CalendarDuration.Days(1)", true)]
    public void ChainedCalls_KeepEachSitesOwnDecision(string first, string second, bool firstRejects)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Owner
            private pure Shift(day: Date, span: CalendarDuration): Date
              rejects CalendarShiftFault
            { return day.plus({{first}}).plus({{second}}); }
            """);
        var (_, _, shapes, rejections, _, _) = ScalarLiteralOperands.EmitMaps(module, [module]);
        var ordered = shapes.OrderBy(shape => shape.Key.End!.Column).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.Equal(ordered[firstRejects ? 0 : 1].Key, Assert.Single(rejections).Key);
        Assert.Equal("CalendarShiftFault", Assert.Single(rejections).Value);
        Assert.EndsWith(").Value", ordered[firstRejects ? 1 : 0].Value, System.StringComparison.Ordinal);
    }

    /// <summary>The members the table says reject, read from the table so a new
    /// one crosses every case below without being listed.</summary>
    private static readonly TemporalMembers.Member[] Rejecting =
        TemporalMembers.All.Where(m => m.Rejects is not null).ToArray();

    /// <summary>The members the table says are TOTAL and take the same
    /// receiver and argument as a rejecting one — the silence side.</summary>
    private static readonly TemporalMembers.Member[] TotalSiblings =
        TemporalMembers.All
            .Where(m => m.Rejects is null
                && Rejecting.Any(r => r.Receiver == m.Receiver && r.Argument == m.Argument))
            .ToArray();

    public static TheoryData<string, int> Cells()
    {
        var cells = new TheoryData<string, int>();
        foreach (var m in Rejecting)
        {
            cells.Add(Rule(m, m.Result, $"  return subject.{m.Name}(arg);"), 1);
            cells.Add(Rule(m, m.Result, $"  let up = subject.{m.Name}(arg);\n  return up;"), 1);
            // Two textually identical conversions in one body are two sites,
            // under either key.
            cells.Add(
                Rule(m, m.Result,
                    $"  let a = subject.{m.Name}(arg);\n"
                    + $"  let b = subject.{m.Name}(arg);\n  return b;"),
                2);
            // A verify row is an expression root the emitter lowers and the VC
            // roots do not reach, so it is counted here too.
            cells.Add(Verifying(m), 1);
        }
        foreach (var m in TotalSiblings)
            cells.Add(Rule(Channelling(m), m.Result, $"  return subject.{m.Name}(arg);"), 0);
        return cells;
    }

    /// <summary>The rejecting member a total sibling shares its receiver and
    /// argument with, so the silence cell still carries a `rejects` clause and
    /// measures the member rather than the clause.</summary>
    private static TemporalMembers.Member Channelling(TemporalMembers.Member total) =>
        Rejecting.First(r => r.Receiver == total.Receiver && r.Argument == total.Argument);

    private static string Rule(TemporalMembers.Member m, string result, string body) =>
        "module Test.Owner\n"
        + $"pure Op(subject: {m.Receiver}, arg: {m.Argument}): {result}\n"
        + $"  rejects {m.Rejects}\n"
        + "{\n" + body + "\n}\n";

    /// <summary>
    /// A sample value of each type a cell needs, in the spelling an expression
    /// position takes.
    /// </summary>
    private static string Sample(string? type) => type switch
    {
        "Date" => "Date(\"2026-01-20\")",
        "LocalDateTime" => "LocalDateTime(\"2026-01-20T12:00\")",
        "Zone" => "Zone.Utc",
        "CalendarDuration" => "CalendarDuration.Months(1)",
        _ => throw new System.ArgumentOutOfRangeException(nameof(type), type, "No sample value"),
    };

    /// <summary>
    /// A conversion written so its RESULT is its own receiver's type again, so
    /// a row input can carry one. <c>Date.plus</c> already gives a
    /// <c>Date</c>; <c>LocalDateTime.at</c> reaches the timeline and comes back
    /// through the projection.
    /// <para>
    /// Hand-written, because the way back is a property of the member rather
    /// than of the table. <see cref="TheRejectingPopulation_IsWhatTheCellsCover"/>
    /// is what fails when a third rejecting member arrives without a row here.
    /// </para>
    /// </summary>
    private static string RoundTrip(TemporalMembers.Member m) => m.Name switch
    {
        "at" => $"{Sample(m.Receiver)}.at(Zone.Of(\"UTC\")).in({Sample(m.Argument)})",
        "plus" => $"{Sample(m.Receiver)}.plus({Sample(m.Argument)})",
        _ => throw new System.ArgumentOutOfRangeException(nameof(m), m.Name, "No round trip"),
    };

    /// <summary>A conversion inside a <c>verify</c> row rather than in the
    /// body, so the cell reaches an expression root that is not a code
    /// root.</summary>
    private static string Verifying(TemporalMembers.Member m) =>
        "module Test.Owner\n"
        + $"pure Op(subject: {m.Receiver}, arg: {m.Argument}): {m.Receiver}\n"
        + $"  rejects {m.Rejects}\n"
        + "  verify \"a row that converts\" {\n"
        + $"    ({RoundTrip(m)}, {Sample(m.Argument)})\n"
        + $"      == {Sample(m.Receiver)}\n"
        + "  }\n"
        + "{\n  return subject;\n}\n";

    private static (ModuleDecl Module, ModuleAnalysis Analysis) Parse(string source)
    {
        var module = TrulicParser.Parse(source);
        return (module, ModuleAnalysis.Build(module, [module]));
    }

    /// <summary>
    /// Every rejecting member's UNHANDLED diagnostic is written from the table:
    /// it names the member as an author spells it, the receiver it hangs off,
    /// the channel it rejects with, and every TOTAL sibling the table offers.
    /// <para>
    /// Hard-coded wording goes wrong: "converts a `Date` upward" is not what a
    /// calendar shift does, an argument type printed in lower case is a
    /// spelling the language does not have, and the total sibling is offered
    /// nowhere else an author who wrote the MEMBER would reach.
    /// </para>
    /// <para>
    /// Derived on both axes: the population is the table's rejecting rows, and
    /// each expected fragment is read off the row rather than written here. A
    /// member added to the table crosses this without an edit.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RejectingMembers))]
    public void TheUnhandledDiagnostic_NamesTheMemberAndItsTotalSibling(
        string receiver, string name)
    {
        var member = TemporalMembers.Of(receiver, name)!.Value;
        var source = "module Test.Owner\n"
            + $"pure Op(subject: {member.Receiver}, arg: {member.Argument}): {member.Result}\n"
            + "{\n" + $"  return subject.{member.Name}(arg);" + "\n}\n";

        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Single(d => d.Code == DiagnosticCodes.UnhandledRejection);

        Assert.Contains(
            $"`{TemporalMembers.Spelling(member)}` on a `{member.Receiver}`",
            reported.Message,
            System.StringComparison.Ordinal);
        Assert.Contains(member.Rejects!, reported.Message, System.StringComparison.Ordinal);
        foreach (var sibling in TemporalMembers.TotalSiblingsOf(member))
            Assert.Contains($"`{sibling}`", reported.Message, System.StringComparison.Ordinal);

        // The argument's own name, never a case-folded one. `calendarduration`
        // is not a type this language has, and a remedy that spells one is a
        // remedy an author cannot follow.
        Assert.DoesNotContain(
            member.Argument!.ToLowerInvariant(), reported.Message, System.StringComparison.Ordinal);
    }

    /// <summary>Every rejecting member the table carries, so a new one is
    /// crossed by the theory above with no edit.</summary>
    public static TheoryData<string, string> RejectingMembers()
    {
        var data = new TheoryData<string, string>();
        foreach (var m in Rejecting) data.Add(m.Receiver, m.Name);
        return data;
    }

    /// <summary>Every rejecting member the table carries has at least one total
    /// sibling, which is what makes the clause above load-bearing rather than
    /// usually empty.</summary>
    [Fact]
    public void EveryRejectingMember_HasATotalSibling()
    {
        var bare = Rejecting
            .Where(m => TemporalMembers.TotalSiblingsOf(m).Count == 0)
            .Select(m => $"{m.Receiver}.{m.Name}")
            .ToList();

        Assert.True(bare.Count == 0,
            "rejecting member(s) the table offers no total alternative for: "
            + string.Join(", ", bare));
    }

    /// <summary>
    /// The two views of the one decision name the same sites. A consumer that
    /// grew its own collector for the second key would drift here first.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void TheTwoViews_NameTheSameSites(string source, int expected)
    {
        var (module, analysis) = Parse(source);
        var sites = TemporalRejectionSites.Collect(module, analysis);

        var fromNodes = sites.ByNode.Keys
            .Select(c => new TemporalMembers.Site(c.Location, c.End, 0))
            .ToHashSet();

        Assert.Equal(expected, sites.ByNode.Count);
        Assert.Equal(expected, sites.ByLocation.Count);
        Assert.Equal(
            fromNodes.OrderBy(s => s.Start.Line).ThenBy(s => s.Start.Column),
            sites.ByLocation.Keys.OrderBy(s => s.Start.Line).ThenBy(s => s.Start.Column));
    }

    /// <summary>
    /// The emitter is handed a shape for every temporal site and a channel for
    /// the rejecting ones, and the two maps come from two walks. A site with a
    /// rejecting member's shape and no channel emits a bare <c>Result</c>; a
    /// site with a channel and another member's shape wraps a value that never
    /// was one. Neither is expressible while this holds.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void TheShapeMap_AndTheRejectionMap_AgreeOnEverySite(string source, int expected)
    {
        var module = TrulicParser.Parse(source);
        var (_, _, shapes, rejections, _, _) = ScalarLiteralOperands.EmitMaps(module, [module]);

        var shapeToChannel = Rejecting.ToDictionary(m => m.Shape, m => m.Rejects!);

        foreach (var (site, channel) in rejections)
        {
            Assert.True(shapes.TryGetValue(site, out var shape),
                $"a site the emitter would wrap in a `{channel}` channel carries no shape, so "
                + "the emitter lowers nothing there.");
            Assert.True(shapeToChannel.TryGetValue(shape!, out var owned) && owned == channel,
                $"a site carrying the `{channel}` channel lowers to `{shape}`, which is not the "
                + "shape of a member that rejects with it.");
        }

        foreach (var (site, shape) in shapes)
        {
            if (!shapeToChannel.TryGetValue(shape, out var channel)) continue;
            Assert.True(rejections.TryGetValue(site, out var carried) && carried == channel,
                $"a site lowering to `{shape}` produces a `{channel}` and the emitter is not "
                + "told, so the call's Result reaches a slot the value belongs in.");
        }

        Assert.Equal(expected, rejections.Count);
    }

    /// <summary>
    /// The table's rejecting population, asserted so a member added to it
    /// without a cell above cannot pass by being absorbed into the rules.
    /// </summary>
    [Fact]
    public void TheRejectingPopulation_IsWhatTheCellsCover()
    {
        Assert.Equal(
            ["Date.plus", "LocalDateTime.at", "LocalDateTime.plus"],
            Rejecting.Select(m => $"{m.Receiver}.{m.Name}")
                .OrderBy(n => n, System.StringComparer.Ordinal).ToArray());
        Assert.Equal(
            ["Date.plusClamping", "LocalDateTime.atEarlier", "LocalDateTime.atLater",
                "LocalDateTime.plusClamping"],
            TotalSiblings.Select(m => $"{m.Receiver}.{m.Name}")
                .OrderBy(n => n, System.StringComparer.Ordinal).ToArray());
        Assert.Equal(
            (Rejecting.Length * 4) + TotalSiblings.Length, Cells().Count);
    }

    /// <summary>
    /// Every distinct shape belongs to one member, which is what lets the
    /// agreement above read a channel back out of a shape. Two members sharing
    /// a shape would make that lookup answer for the wrong one.
    /// </summary>
    [Fact]
    public void EveryMemberShape_NamesOneMember()
    {
        Assert.Equal(
            TemporalMembers.All.Count,
            TemporalMembers.All.Select(m => m.Shape).Distinct(System.StringComparer.Ordinal).Count());
    }
}
