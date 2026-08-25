using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// One owner answers "does this call site reject", and every consumer reads it
/// (#797, ADR-0029).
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
            cells.Add(Rule($"  return local.{m.Name}(zone);"), 1);
            cells.Add(Rule($"  let up = local.{m.Name}(zone);\n  return up;"), 1);
            // Two textually identical conversions in one body are two sites,
            // under either key.
            cells.Add(
                Rule($"  let a = local.{m.Name}(zone);\n"
                    + $"  let b = local.{m.Name}(zone);\n  return b;"),
                2);
            // A verify row is an expression root the emitter lowers and the VC
            // roots do not reach, so it is counted here too.
            cells.Add(Verifying(m.Name), 1);
        }
        foreach (var m in TotalSiblings)
            cells.Add(Rule($"  return local.{m.Name}(zone);"), 0);
        return cells;
    }

    private static string Rule(string body) =>
        "module Test.Owner\n"
        + "pure Op(local: DateTime, zone: Zone): Instant\n"
        + "  rejects DaylightSavingFault\n"
        + "{\n" + body + "\n}\n";

    /// <summary>A conversion inside a <c>verify</c> row rather than in the
    /// body, so the cell reaches an expression root that is not a code
    /// root.</summary>
    private static string Verifying(string member) =>
        "module Test.Owner\n"
        + "pure Op(local: DateTime, zone: Zone): Instant\n"
        + "  rejects DaylightSavingFault\n"
        + "  verify \"a row that converts\" {\n"
        + $"    (DateTime(\"2026-01-20T12:00\").{member}(Zone.Utc).in(Zone.Utc), Zone.Utc)\n"
        + "      == Instant(\"2026-01-20T12:00:00Z\")\n"
        + "  }\n"
        + "{\n  return local.atEarlier(zone);\n}\n";

    private static (ModuleDecl Module, ModuleAnalysis Analysis) Parse(string source)
    {
        var module = TrulicParser.Parse(source);
        return (module, ModuleAnalysis.Build(module, [module]));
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
        var (_, _, shapes, rejections) = ScalarLiteralOperands.EmitMaps(module, [module]);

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
        Assert.Single(Rejecting);
        Assert.Equal(2, TotalSiblings.Length);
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
