using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The wrapping axis of the verify subject keyword <c>it</c> (ADR-0012, #651).
/// <para>
/// <c>ManifestEmitter</c> lowers <c>it(args)</c> to a call on the function under
/// test BEFORE the rewrite that derives <c>MatchExpr.SubjectIsBoolean</c>, so
/// the rewrite types the lowered call instead of declining an <c>ItExpr</c>
/// application. Typing it makes the annotation follow the EMITTED return shape,
/// and that shape is not always the declared one: an effective <c>rejects</c>
/// emits <c>Result&lt;T, E&gt;</c> and an inferred <c>emit</c> emits
/// <c>DomainOutcome&lt;T&gt;</c> (<c>FunctionEmitter.BuildReturnType</c>,
/// <c>IntentInferrer.InferEmits</c>). A wrapper is not a Boolean, so a
/// <c>true</c>/<c>false</c> pair does not close its switch and the
/// <c>_ =&gt; throw</c> fallback must stay.
/// </para>
/// <para>
/// Each cell pins three observables that can disagree: the emitted return type
/// of the subject, read back out of the domain code rather than claimed here;
/// the fallback count in the manifest; and the whole-program classification. An
/// annotation that guessed Boolean over a wrapper drops the fallback while the
/// return type stays wrapped, and no single observable shows that.
/// </para>
/// <para>
/// The three wrapped cells are invariant violations, and this grid pins them
/// rather than fixes them: a nested <c>it(args)</c> emits the wrapper itself, so
/// the C# constant patterns face a <c>Result&lt;,&gt;</c> or
/// <c>DomainOutcome&lt;&gt;</c> scrutinee (CS0029). That defect is independent
/// of the fallback — it is the same on both sides of #651 — and it is recorded
/// in <c>artifacts/ship-plan-689/deferred.md</c>.
/// </para>
/// <para>
/// <b>The four shapes are hand-kept, not derived.</b> Nothing here asks
/// <c>FunctionEmitter.BuildReturnType</c> which wrappers it can emit, so a
/// FIFTH wrapper would join the emitter and never join this table, and every
/// cell would stay green while a subject of that shape went unmeasured.
/// <see cref="EveryEmittedReturnShapeIsCovered"/> holds the counts and the
/// distinct shapes, so a member cannot leave silently; it cannot report one
/// that never arrived. Adding a wrapper therefore costs an explicit cell.
/// </para>
/// </summary>
public class SubjectApplicationEmissionPhaseE2ETests
{
    /// <param name="EmittedReturn">
    /// The C# return type the subject's own emitted signature carries. Read back
    /// out of the domain code, so a cell cannot pass because the fixture quietly
    /// stopped wrapping.
    /// </param>
    /// <param name="Fallbacks">
    /// How many <c>_ =&gt; throw</c> arms the module's manifest carries. Each
    /// fixture holds exactly one <c>match</c> in a row, so this is that match's
    /// fallback.
    /// </param>
    private sealed record Cell(
        string EmittedReturn,
        int Fallbacks,
        string Expected,
        IReadOnlyList<(string Name, string Source)> Sources);

    private const string Row = """
          verify "`it` applied inside a match subject" {
            (match it(false) { true => false
              false => true }) == true
          }
        """;

    private static readonly IReadOnlyDictionary<string, Cell> Cells =
        new Dictionary<string, Cell>(StringComparer.Ordinal)
        {
            // The unwrapped subject: the emitted call IS the Boolean, the pair
            // closes the switch, and a fallback on it is CS8510 — #651 itself,
            // and probes/602-it-subject-in-verify-row.
            ["total"] = new("bool", 0, "clean",
            [
                ("App.trulic", $$"""
                    module App

                    pure Flip(b: Boolean): Boolean
                    {{Row}}
                    {
                      return !b;
                    }

                    """),
            ]),
            // An effective `rejects` wraps the success type in Result<T, E>.
            ["rejects"] = new("Result<bool, Err>", 1, "invariant-violation CS0029",
            [
                ("App.trulic", $$"""
                    module App

                    error Err {
                      Bad
                    }

                    pure Flip(b: Boolean): Boolean
                      rejects Err
                      check !b rejects Err.Bad
                      verify "flips false" {
                        (false) == true
                      }
                      verify "refuses true" {
                        (true) rejects Err.Bad
                      }
                    {{Row}}
                    {
                      return !b;
                    }

                    """),
            ]),
            // An `emit` in the body infers DomainOutcome<T>, which this module
            // answers on its own.
            ["emits"] = new("DomainOutcome<bool>", 1, "invariant-violation CS0029",
            [
                ("App.trulic", $$"""
                    module App

                    union Flipped {
                      Toggled(Value: Boolean)
                    }

                    contextual Flip(b: Boolean): Boolean
                    {{Row}}
                    {
                      emit Flipped.Toggled { Value: b };
                      return !b;
                    }

                    """),
            ]),
            // The wrapping is IMPORTED: `Flip` emits nothing of its own and
            // wraps only because the callee it imports emits. `IntentInferrer`
            // needs the module set to see that, and the module set is what
            // `ManifestEmitter` hands the rewrite.
            ["emits-through-an-import"] = new("DomainOutcome<bool>", 1, "invariant-violation CS0029",
            [
                ("Lib.trulic", """
                    module Cl.Lib

                    union Noted {
                      Happened(Value: Boolean)
                    }

                    contextual Note(b: Boolean): Boolean
                      verify "notes the flag" {
                        (true) == true emits [
                          Noted.Happened { Value: true },
                        ]
                      }
                    {
                      emit Noted.Happened { Value: b };
                      return b;
                    }

                    """),
                ("App.trulic", $$"""
                    module Cl.App

                    import Cl.Lib

                    contextual Flip(b: Boolean): Boolean
                    {{Row}}
                    {
                      Lib.Note(b);
                      return !b;
                    }

                    """),
            ]),
        };

    public static TheoryData<string> WrappingCells()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cells.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(WrappingCells))]
    public void TheFallbackFollowsTheEmittedReturnShape(string cell)
    {
        var expected = Cells[cell];
        var emitted = Emit(expected.Sources);

        var signature = emitted
            .Where(file => file.HintName.EndsWith("Functions.g.cs", StringComparison.Ordinal))
            .SelectMany(file => file.SourceText.Split('\n'))
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Contains(" Flip(bool b)", StringComparison.Ordinal));
        Assert.True(signature is not null, $"'{cell}' emitted no signature for `Flip`.");
        Assert.Equal($"public static {expected.EmittedReturn} Flip(bool b)", signature);

        var manifest = emitted
            .Single(file => file.HintName.Contains("VerificationManifest", StringComparison.Ordinal)
                && file.SourceText.Contains("it_applied_inside_a_match_subject", StringComparison.Ordinal))
            .SourceText;
        var fallbacks = manifest
            .Split("_ => throw new InvalidOperationException(\"Non-exhaustive match\")").Length - 1;
        Assert.True(expected.Fallbacks == fallbacks,
            $"'{cell}' emits {fallbacks} fallback arm(s) for a `{expected.EmittedReturn}` subject, "
            + $"expected {expected.Fallbacks}. A fallback on a `bool` subject that the literal pair "
            + "closes is CS8510; a MISSING one on a wrapped subject drops an arm that can still run.");
    }

    [Theory]
    [MemberData(nameof(WrappingCells))]
    public void EachCellClassifiesExactly(string cell)
    {
        var expected = Cells[cell];
        var outcome = InvariantClassifier.ClassifySources(expected.Sources);
        var parts = expected.Expected.Split(' ');

        Assert.True(outcome.Status == parts[0],
            $"'{cell}' is '{outcome.Render()}' but expected '{expected.Expected}'.\n{outcome.Detail}");
        Assert.Equal(
            parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToArray(),
            outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The population, asserted as counts so a cell cannot be deleted to make a
    /// row green and a new wrapping form cannot arrive unmeasured. Exactly one
    /// shape is unwrapped, and it is the only one that drops the fallback.
    /// </summary>
    [Fact]
    public void EveryEmittedReturnShapeIsCovered()
    {
        Assert.Equal(4, Cells.Count);
        Assert.Equal(1, Cells.Values.Count(c => c.Fallbacks == 0));
        Assert.Equal(3, Cells.Values.Count(c => c.Fallbacks == 1));
        Assert.Equal(
            new[] { "DomainOutcome<bool>", "Result<bool, Err>", "bool" },
            Cells.Values.Select(c => c.EmittedReturn).Distinct()
                .OrderBy(t => t, StringComparer.Ordinal).ToArray());
        Assert.All(Cells.Values, c => Assert.Equal(c.Fallbacks == 0, c.EmittedReturn == "bool"));
    }

    private static List<(string HintName, string SourceText)> Emit(
        IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = sources.Select(s => TrulicParser.Parse(s.Source)).ToList();
        return CodeGenPipeline.EmitProject(
            modules, sources.Select(s => s.Name).ToList(), config: null).ToList();
    }
}
