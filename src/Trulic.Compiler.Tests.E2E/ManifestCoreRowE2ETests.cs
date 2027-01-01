using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Values the emitters write from the core IR outside a body: an expected value an alias's check refuses fails its
/// row with the value as written, in an <c>is { … }</c> field and beside an <c>emits</c> list alike; a tag's arguments
/// reach its attribute; and a text written at a slot that aliases <c>Date</c> enters the alias.
/// </summary>
public class ManifestCoreRowE2ETests
{
    [Fact]
    public void ARefusedSetElementFailsEqualityAndPassesInequality()
    {
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows("""
            module Probe.Quantities
            error Invalid { NotPositive }
            shape Quantity { N: Integer, check N > 0 rejects Invalid.NotPositive }
            pure Make(): Set<Quantity> {
              return Set<Quantity> { Quantity { N: 1 } }
              verify "checked quantities" {
                () == Set<Quantity> { Quantity { N: 1 } }
                () == Set<Quantity> { Quantity { N: -1 } }
                () != Set<Quantity> { Quantity { N: -1 } }
              }
            }
            """);
        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Fail, VerifyOutcome.Pass],
            rows.Where(row => row.Name.StartsWith("Make_", StringComparison.Ordinal)).Select(row => row.Outcome));
    }

    [Fact]
    public void AnExpectedValueTheAliasRefuses_FailsTheRow_InAFieldAndBesideEvents()
    {
        const string source = """
            module Probe.Refused

            error RadiusError {
              NotPositive
            }

            type Radius: Integer
              check value > 0 rejects RadiusError.NotPositive

            shape Box {
              R: Radius
            }

            union Ev {
              Pinged(N: Integer)
            }

            pure Make(): Box
            {
              return Box { R: 1 }

              verify "field" {
                () is { R: 1 }
                () is { R: -1 }
              }
            }

            pure Ping(): Radius
            {
              emit Ev.Pinged { N: 2 }
              return 2

              verify "events" {
                () == 2 emits [Ev.Pinged { N: 2 }]
                () == -2 emits [Ev.Pinged { N: 2 }]
              }
            }
            """;

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);

        Assert.Equal(
            [VerifyOutcome.Pass, VerifyOutcome.Fail, VerifyOutcome.Pass, VerifyOutcome.Fail],
            rows.Select(row => row.Outcome));
        Assert.Equal("mismatch at R", rows[1].Context.Actual);
        Assert.Equal("-2", rows[3].Context.Expected);
    }

    /// <summary>
    /// Only a check refusing the expected record makes the row compare with the value as written. A value inside the
    /// record that throws for another reason, such as an overflowing call, leaves the row unverified, whether the row
    /// expects the record or expects its absence.
    /// </summary>
    [Fact]
    public void AnExpectedRecordWhoseFieldThrows_LeavesTheRowUnverified_WhileARefusedOneFailsOrPasses()
    {
        const string source = """
            module Probe.Thrown

            error RadiusError {
              NotPositive
            }

            type Radius: Integer
              check value > 0 rejects RadiusError.NotPositive

            shape Box {
              R: Radius
              N: Integer
            }

            pure Inc(n: Integer): Integer
            {
              return n + 1

              verify "inc" { (1) == 2 }
            }

            pure HelperRefuses(v: Integer): Integer
            {
              return [v].map(x => Box { R: x, N: 0 }.N).sum(n => n)

              verify "ok" { (1) == 0 }
            }

            pure Make(): Box
            {
              return Box { R: 1, N: 0 }

              verify "records" {
                () == Box { R: 1, N: Inc(9223372036854775807) }
                () != Box { R: 1, N: Inc(9223372036854775807) }
                () == Box { R: 1, N: HelperRefuses(-1) }
                () != Box { R: 1, N: HelperRefuses(-1) }
                () == Box { R: -1, N: 0 }
                () != Box { R: -1, N: 0 }
                () == Box { R: match 1 { 1 => -1, _ => 1 }, N: 0 }
                () != Box { R: match 1 { 1 => -1, _ => 1 }, N: 0 }
                () == Box { R: 1, N: true ? 0 : Inc(9223372036854775807) }
                () == Box { R: 1, N: 0 }
              }
            }
            """;

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source)
            .Where(row => row.Name.StartsWith("Make_", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(
            [
                VerifyOutcome.Unverified, VerifyOutcome.Unverified,
                VerifyOutcome.Unverified, VerifyOutcome.Unverified,
                VerifyOutcome.Fail, VerifyOutcome.Pass,
                VerifyOutcome.Fail, VerifyOutcome.Pass,
                VerifyOutcome.Pass, VerifyOutcome.Pass,
            ],
            rows.Select(row => row.Outcome));
        Assert.All(rows.Take(2), row => Assert.Contains("overflow", row.Context.Message, StringComparison.OrdinalIgnoreCase));
        Assert.All(rows.Skip(2).Take(2), row => Assert.Contains("Radius", row.Context.Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// A check refuses the expected value only where the row builds it: a record's own check and a check nested under
    /// the alias the expected value enters refuse it, so <c>==</c> fails and <c>!=</c> passes. A call the value
    /// reads, the checks of its arguments included, is no part of the construction: its refusal leaves the row
    /// unverified, also when a <c>match</c> that otherwise builds a checked value selects it, with or without a binding.
    /// </summary>
    [Fact]
    public void OnlyTheExpectedConstructionRefuses_NotTheCallsItReads()
    {
        const string source = """
            module Probe.Frames

            error ProbeError {
              NotPositive
              Negative
            }

            type Radius: Integer
              check value > 0 rejects ProbeError.NotPositive

            shape Box {
              R: Radius
              N: Integer
            }

            shape Checked {
              N: Integer
              check N > 0 rejects ProbeError.NotPositive
            }

            shape Outer {
              C: Checked
            }

            type Wrapped: Box
              check value.N >= 0 rejects ProbeError.Negative

            pure Read(r: Radius): Integer
            {
              return r

              verify "read" { (1) == 1 }
            }

            pure HelperRefuses(v: Integer): Integer
            {
              return [v].map(x => Box { R: x, N: 0 }.N).sum(n => n)

              verify "ok" { (1) == 0 }
            }

            pure MakeChecked(): Checked
            {
              return Checked { N: 1 }

              verify "record check" {
                () == Checked { N: -1 }
                () != Checked { N: -1 }
              }
            }

            pure MakeWrapped(): Wrapped
            {
              return Box { R: 1, N: 0 }

              verify "nested under an alias" {
                () == Box { R: -1, N: 0 }
                () != Box { R: -1, N: 0 }
              }
            }

            pure MakeBox(): Box
            {
              return Box { R: 1, N: 0 }

              verify "calls" {
                () == Box { R: 1, N: Read(-1) }
                () != Box { R: 1, N: Read(-1) }
                () != Box { R: match 1 { 1 => HelperRefuses(-1), _ => -1 }, N: 0 }
                () != Box { R: match Some(-1) { Some(n) => HelperRefuses(n), None => -1 }, N: 0 }
              }
            }

            pure MakeOuter(): Outer
            {
              return Outer { C: Checked { N: 1 } }

              verify "nested update" {
                () == MakeOuter() with { C.N: -1 }
                () != MakeOuter() with { C.N: -1 }
                () != MakeOuter() with { C.N: Read(-1) }
              }
            }
            """;

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source)
            .Where(row => row.Name.StartsWith("Make", StringComparison.Ordinal))
            .Select(row => $"{row.Name}: {row.Outcome}");

        Assert.Equal(
            [
                "MakeChecked_record_check_Case1: Fail",
                "MakeChecked_record_check_Case2: Pass",
                "MakeWrapped_nested_under_an_alias_Case1: Fail",
                "MakeWrapped_nested_under_an_alias_Case2: Pass",
                "MakeBox_calls_Case1: Unverified",
                "MakeBox_calls_Case2: Unverified",
                "MakeBox_calls_Case3: Unverified",
                "MakeBox_calls_Case4: Unverified",
                "MakeOuter_nested_update_Case1: Fail",
                "MakeOuter_nested_update_Case2: Pass",
                "MakeOuter_nested_update_Case3: Unverified",
            ],
            rows);
    }

    /// <summary>
    /// A tag's arguments are written from the module's core IR into the attribute, in the order the tag declares its
    /// fields: a text with a quote, a negative number and a truth value each reach the host as written.
    /// </summary>
    [Fact]
    public void ATagsArguments_ReachTheAttributeInDeclarationOrder()
    {
        var assembly = TimeTextJsonBoundaryGridTests.Compile("""
            module Probe.Tags

            tag Owner {
              Team: String
              Tier: Integer
              Audited: Boolean
            }

            shape Ledger {
              @Owner(Tier: -2, Team: "Pay" + "\"ments", Audited: !false && 1 < 0x0F)
              Amount: Integer
            }
            """);

        var attribute = assembly.GetType("Probe.Tags.Ledger")!.GetProperty("Amount")!.GetCustomAttributes(false)
            .Single(candidate => candidate.GetType().Name == "OwnerAttribute");
        string Read(string property) => Convert.ToString(
            attribute.GetType().GetProperty(property)!.GetValue(attribute), System.Globalization.CultureInfo.InvariantCulture)!;
        Assert.Equal(["Pay\"ments", "-2", "True"], [Read("Team"), Read("Tier"), Read("Audited")]);
    }

    [Fact]
    public void ATextAtASlotThatAliasesDate_EntersTheAlias()
    {
        const string source = """
            module Probe.Born

            type Birthday: Date
            type Born: Birthday

            pure BirthYear(b: Born): Integer
            {
              return b.Year

              verify "year" {
                ("2000-03-04") == 2000
                ("2001-03-04") == 2000
              }
            }
            """;

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);

        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Fail], rows.Select(row => row.Outcome));
    }

    /// <summary>A row of an extern that answers <c>Result&lt;Pair, E&gt;</c> checks the success value: an <c>is { … }</c>
    /// field item names a field of <c>Pair</c>, as a predicate item and an expected value do.</summary>
    [Fact]
    public void AFieldItemOfAnExternRow_ReadsTheSuccessValue()
    {
        var shapes = TrulicParser.Parse("""
            module Probe.Shapes

            shape Pair {
              A: Integer
              B: Integer
            }
            """);
        var remote = TrulicParser.Parse("""
            extern module Probe.Remote impl "Remote.impl.cs"

            import Probe.Shapes

            error FetchError {
              Missing
            }

            public extern Fetch(): Result<Pair, FetchError>
              because "the host builds the pair"
              verify "pair" {
                () is { A: 1 }
                () is { A: 2 }
                () is { A + B == 3 }
                () == Pair { A: 1, B: 2 }
              }
            """);
        var analysis = SemanticAnalyzer.Analyze([shapes, remote]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}"));
        var emitted = Trulic.Compiler.CodeGen.CodeGenPipeline
            .EmitProject(analysis.Modules, ["Shapes.trulic", "Remote.trulic"], config: null).ToList();
        var trees = emitted.Select(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using Trulic.Runtime;
                using Probe.Shapes;
                namespace Probe.Remote;
                public static partial class RemoteFunctions
                {
                    private static partial Result<Pair, FetchError> Fetch__Impl() => Result.Ok<Pair, FetchError>(new Pair(1, 2));
                }
                """, path: "Remote.impl.cs"));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(RoslynReferences.CreateCompilation(trees), pe, emitted, "The extern did not compile");

        var outcomes = RoslynReferences.RunInCollectible(pe, assembly => EmittedManifest.EntriesIn(assembly).Select(entry =>
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            return context.Outcome;
        }).ToList());

        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Fail, VerifyOutcome.Pass, VerifyOutcome.Pass], outcomes);
    }
}
