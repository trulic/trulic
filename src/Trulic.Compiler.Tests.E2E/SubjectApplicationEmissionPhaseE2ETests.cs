using System.Reflection;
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
/// Three of the four wrapped cells are invariant violations, and this grid pins
/// them rather than fixes them: a nested <c>it(args)</c> emits the wrapper
/// itself, so the C# constant patterns face a <c>DomainOutcome&lt;&gt;</c>
/// scrutinee (CS0029). That defect is independent of the fallback — it is the
/// same on both sides of #651 — and it is recorded in
/// <c>artifacts/ship-plan-689/deferred.md</c>. The <c>rejects</c> cell is clean:
/// its lowered call is a match over a rejecting call, which the emitter lowers
/// as the handling form (language reference §4.2), so a literal arm reads the
/// success value. Analysis reads <c>it(args)</c> as the same call, so it judges
/// the kinds the arms leave uncovered (TRULIC2077,
/// <c>probes/651-nested-it-on-a-wrapped-subject</c>).
/// </para>
/// <para>
/// <b>The axis is derived from the emitter.</b>
/// <c>FunctionEmitter.BuildReturnType</c> applies its two wrappers
/// independently, so it produces 2^2 shapes over one success type, and
/// <see cref="EveryEmittedReturnShapeIsCovered"/> reads those wrapper names out
/// of that method's IL. A third wrapper added there demands eight cells and
/// fails this class until it gets them. The same read holds
/// <c>CallResultShapeTests.TheWrappersAreExactlyTheOnesTheEmitterCanProduce</c>
/// in the unit suite; it is taken again here because the two suites are
/// separate assemblies.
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
            ["rejects"] = new("global::Trulic.Runtime.Result<bool, Err>", 1, "clean",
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
            ["emits"] = new("global::Trulic.Runtime.DomainOutcome<bool>", 1, "invariant-violation CS0029",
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
            // Both conditions at once. `BuildReturnType` applies them
            // independently, so the wrappers compose and the success type sits
            // two deep.
            ["emits-and-rejects"] = new("global::Trulic.Runtime.Result<global::Trulic.Runtime.DomainOutcome<bool>, Err>", 1, "invariant-violation CS0029",
            [
                ("App.trulic", $$"""
                    module App

                    union Ev {
                      Happened
                    }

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
                      emit Ev.Happened;
                      return !b;
                    }

                    """),
            ]),
            // The wrapping is IMPORTED: `Flip` emits nothing of its own and
            // wraps only because the callee it imports emits. `IntentInferrer`
            // needs the module set to see that, and the module set is what
            // `ManifestEmitter` hands the rewrite.
            ["emits-through-an-import"] = new("global::Trulic.Runtime.DomainOutcome<bool>", 1, "invariant-violation CS0029",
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
            .Split("_ => throw new global::System.InvalidOperationException(\"Non-exhaustive match\")").Length - 1;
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
    /// The population, crossed against the emitter rather than recalled: the
    /// shapes are the cross product of the wrappers
    /// <c>FunctionEmitter.BuildReturnType</c> applies, which this reads out of
    /// that method's IL. A third wrapper there demands eight cells and fails
    /// here until it gets them.
    /// </summary>
    /// <remarks>
    /// The shapes are the population; the cells are routes to them. One shape —
    /// <c>DomainOutcome&lt;T&gt;</c> — carries two cells, because the emit
    /// answer has two provenances: this module's own <c>emit</c>, and an
    /// imported callee's transitive one. Both are required, so both are cells,
    /// and the count below separates the two questions.
    /// </remarks>
    [Fact]
    public void EveryEmittedReturnShapeIsCovered()
    {
        var wrappers = WrappersTheEmitterApplies();

        // Non-vacuity: an IL read that stops finding the literals collapses the
        // axis, and this must fail rather than pass over an empty one.
        Assert.Equal(
            new[] { "global::Trulic.Runtime.DomainOutcome<", "global::Trulic.Runtime.Result<" },
            wrappers);

        var shapes = Cells.Values.Select(c => c.EmittedReturn)
            .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        // Two wrappers applied independently make four shapes over one success
        // type. Each must have a cell.
        Assert.Equal(1 << wrappers.Length, shapes.Length);
        Assert.All(wrappers, wrapper => Assert.Contains(
            wrapper, string.Join(" ", shapes), StringComparison.Ordinal));

        // The routes to those shapes, counted so a cell cannot be deleted to
        // make a theory green.
        Assert.Equal(5, Cells.Count);

        // A shape is WRAPPED exactly when it opens with a wrapper the emitter
        // applies, and a wrapped subject is exactly the one that keeps the
        // fallback. Both halves read the derived wrapper names, so neither can
        // be satisfied by this table alone.
        bool Wrapped(Cell cell) =>
            wrappers.Any(w => cell.EmittedReturn.StartsWith(w, StringComparison.Ordinal));
        Assert.Equal(1, Cells.Values.Count(c => !Wrapped(c)));
        Assert.All(Cells.Values, c => Assert.Equal(c.Fallbacks == 0, !Wrapped(c)));
    }

    /// <summary>
    /// The generic wrapper names <c>FunctionEmitter.BuildReturnType</c> can
    /// apply, read out of its IL string literals. The unit suite takes the same
    /// reading in
    /// <c>CallResultShapeTests.TheWrappersAreExactlyTheOnesTheEmitterCanProduce</c>;
    /// it is repeated here because that class sits in another assembly, and a
    /// grid that recalls its axis is the defect this read prevents.
    /// </summary>
    private static string[] WrappersTheEmitterApplies()
    {
        var buildReturnType = typeof(CodeGenPipeline).Assembly
            .GetType("Trulic.Compiler.CodeGen.FunctionEmitter")!
            .GetMethod("BuildReturnType", BindingFlags.NonPublic | BindingFlags.Static)!;

        var il = buildReturnType.GetMethodBody()?.GetILAsByteArray() ?? [];
        var module = buildReturnType.Module;
        var literals = new List<string>();
        for (var i = 0; i < il.Length - 4; i++)
        {
            if (il[i] != 0x72) continue; // ldstr
            try { literals.Add(module.ResolveString(BitConverter.ToInt32(il, i + 1))); }
            catch (ArgumentException) { }
        }

        return literals
            .Where(literal => literal.EndsWith('<'))
            .Select(literal => literal.TrimStart('{', '0', '}'))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(w => w, StringComparer.Ordinal)
            .ToArray();
    }

    private static List<(string HintName, string SourceText)> Emit(
        IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = sources.Select(s => TrulicParser.Parse(s.Source)).ToList();
        return CodeGenPipeline.EmitProject(
            modules, sources.Select(s => s.Name).ToList(), config: null).ToList();
    }
}
