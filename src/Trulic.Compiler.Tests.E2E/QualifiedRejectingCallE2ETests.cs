using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Same-type rejection auto-propagation (#370) follows the call target through
/// every spelling it can have at emit time (#634).
/// <para>
/// A propagation that requires a bare <c>IdentifierExpr</c> target misses a
/// call the lowering has QUALIFIED and splices a
/// <c>Result&lt;T,E&gt;</c> where the unwrapped value belongs — C# that does not
/// compile after a clean analysis. A qualified target reaches emit
/// two ways: the author writes the import qualifier
/// (<c>Rq.Lib.Risky(n)</c>), or <c>UfcsRewriter</c> qualifies the call into an
/// emitted functions class, which it does for EVERY imported callee and for a
/// same-module callee inside a projection handler.
/// </para>
/// <para>
/// The grid below is derived from its axes — callee rejects or not, call
/// spelling, host, and the POSITION of the call within the host's expression
/// (#707) — so a new value of any axis crosses the others automatically.
/// Clean is the default: every cell must analyse clean AND compile under
/// Roslyn. The rejects axis is what makes the grid two-sided: a total callee
/// must NOT be wrapped, which is the over-fire the propagation could trade for
/// the fix. The position axis is what the first grid lacked: every cell wrote
/// <c>let safe = call(n);</c>, so a propagation that fired only in a
/// <c>let</c> passed all of it (#707).
/// </para>
/// </summary>
public class QualifiedRejectingCallE2ETests
{
    private const string ErrorDecl = """
        /// A failure.
        error E {
          Bad(Why: String)
        }
        """;

    private static string Callee(bool rejects) => rejects
        ? """
          /// Doubles a number, refusing negatives.
          pure Risky(n: Integer): Integer
            rejects E
            verify "doubles a non-negative number" {
              (2) == 4
              (-1) rejects E.Bad
            }
          {
            if (n < 0) {
              reject E.Bad("negative");
            }
            return n * 2;
          }
          """
        : """
          /// Doubles a number.
          pure Risky(n: Integer): Integer
            verify "doubles a number" {
              (2) == 4
            }
          {
            return n * 2;
          }
          """;

    /// <summary>
    /// Where the call sits in the host's expression, as a statement prelude and
    /// the Integer value the host returns. <c>CALL</c> is the callee spelling,
    /// <c>ARG</c> the host's input (<c>n</c>, or the event payload). The
    /// expected value is for input 2 over the doubling callee; the grid
    /// invokes the emitted host and asserts it, and asserts the rejection for
    /// input -1 over the rejecting callee.
    /// <para>
    /// A rejecting call as the SUBJECT of a <c>match</c> is the handling form
    /// (language reference §4.2) and is not propagated, so the rejection for
    /// input -1 does not hold there. The cell is omitted from the
    /// rejecting-callee row; <see cref="RejectingCallHandlingFormE2ETests"/>
    /// crosses that form over the bare and the qualified spelling.
    /// </para>
    /// </summary>
    public sealed record Position(string Id, string Prelude, string Value, int Expected, bool HandlingForm = false);

    private static readonly Position[] Positions =
    [
        new("let-value", "let safe = CALL(ARG);", "safe + 1", 5),
        new("value", "", "CALL(ARG)", 4),
        new("expression-statement", "CALL(ARG);", "ARG + 1", 3),
        new("binary-operand", "", "CALL(ARG) + 1", 5),
        new("call-argument", "", "CALL(CALL(ARG))", 8),
        new("if-condition", "let big = if (CALL(ARG) > 3) { 1 } else { 0 };", "big", 1),
        new("member-receiver", "let t = CALL(ARG).text;", "t.length", 1),
        new("list-element", "let xs = [CALL(ARG)];", "xs.length", 1),
        new("match-subject", "", "match CALL(ARG) {\n    4 => 5\n    _ => 0\n  }", 5, HandlingForm: true),
    ];

    private static string At(string template, string call, string arg) =>
        template.Replace("CALL", call, StringComparison.Ordinal)
            .Replace("ARG", arg, StringComparison.Ordinal)
            .Replace("\\n", "\n", StringComparison.Ordinal);

    /// <summary>The caller: a rejecting function body, or a rejecting
    /// projection handler. Both lower through <c>ExpressionEmitter.EmitBlock</c>
    /// with the same rejection context, and only the handler's same-module call
    /// gets qualified into the functions class.</summary>
    private static string Host(string host, string call, Position position) => host switch
    {
        "function-body" => $$"""
            /// Adds one to a doubled number.
            pure Bump(n: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == {{position.Expected}}
              }
            {
              {{At(position.Prelude, call, "n")}}
              return {{At(position.Value, call, "n")}};
            }
            """,
        "projection-handler" => $$"""
            /// A running total.
            shape Counter {
              Total: Integer
            }

            /// An input event.
            union Ev {
              Tick(G: Integer)
            }

            projection Counter handles Ev rejects E {
              init {
                Total: 0,
              }

              when Tick(evt) {
                {{At(position.Prelude, call, "evt.G")}}
                return Counter { Total: state.Total + ({{At(position.Value, call, "evt.G")}}) };
              }

              verify "adds the doubled payload" {
                [
                  Ev.Tick { G: 2 },
                ] is { Total: {{position.Expected}} }
              }
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host"),
    };

    private const string CalleeModulePath = "Rq.Lib";

    /// <summary>
    /// The QUALIFIERS that name one import, from the rule in
    /// <c>docs/language-reference.md</c> §"Qualified names": the <c>as</c> alias
    /// when one is written, the module path's last segment, and the full dotted
    /// path. An alias ADDS a spelling. It does not replace the other two.
    /// <para>
    /// Derived from that rule rather than from a hand list of cells, so the
    /// grid states the documented contract and the pipeline is measured against
    /// it. An alias that switched the other two spellings off in the analyzer
    /// and the emitter would pass analysis and emit C# naming a class
    /// that is not emitted anywhere.
    /// </para>
    /// </summary>
    private static IEnumerable<string> Qualifiers(string modulePath, string? alias)
    {
        if (alias is not null)
            yield return alias;
        yield return modulePath.Split('.')[^1];
        yield return modulePath;
    }

    /// <summary>The import forms, each with the alias it writes (null for
    /// none).</summary>
    private static readonly (string Axis, string? Alias)[] ImportForms =
    [
        ("plain-import", null),
        ("aliased-import", "Vendor"),
    ];

    private static readonly string[] Hosts = ["function-body", "projection-handler"];

    /// <summary>
    /// The call spellings each layout admits. A same-module callee has no
    /// qualified spelling to write — its qualifier appears only after the
    /// lowering rewrites it — so that layout carries the bare call alone. An
    /// imported callee carries the bare call plus every qualifier that names its
    /// import, so a new import form crosses every host and both callee kinds
    /// with no cell added by hand.
    /// </summary>
    private static IEnumerable<(string Layout, string Spelling, string Call)> Layouts()
    {
        yield return ("same-module", "bare", "Risky");
        foreach (var (axis, alias) in ImportForms)
        {
            yield return (axis, "bare", "Risky");
            foreach (var qualifier in Qualifiers(CalleeModulePath, alias))
                yield return (axis, qualifier, $"{qualifier}.Risky");
        }
    }

    public static IEnumerable<object[]> Cells()
    {
        foreach (var rejects in new[] { true, false })
            foreach (var (layout, spelling, _) in Layouts())
                foreach (var host in Hosts)
                    foreach (var position in Positions)
                    {
                        if (rejects && position.HandlingForm)
                            continue;
                        yield return
                            [rejects ? "rejecting-callee" : "total-callee", layout, spelling, host, position.Id];
                    }
    }

    private static (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<string> Paths) Program(
        bool rejects, string layout, string spelling, string host, string positionId)
    {
        var call = Layouts().Single(l => l.Layout == layout && l.Spelling == spelling).Call;
        var position = Positions.Single(p => p.Id == positionId);
        if (layout == "same-module")
        {
            var single = $"""
                module Rq.App

                {ErrorDecl}

                {Callee(rejects)}

                {Host(host, call, position)}
                """;
            return ([TrulicParser.Parse(single)], ["App.trulic"]);
        }

        var alias = ImportForms.Single(f => f.Axis == layout).Alias;
        var lib = $"""
            module {CalleeModulePath}

            {ErrorDecl}

            {Callee(rejects)}
            """;
        var app = $"""
            module Rq.App

            import {CalleeModulePath}{(alias is null ? "" : " as " + alias)}

            {Host(host, call, position)}
            """;
        return ([TrulicParser.Parse(lib), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"]);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCallSpellingAndPosition_CompilesAndAnswers(
        string callee, string layout, string spelling, string host, string positionId)
    {
        var rejects = callee == "rejecting-callee";
        var position = Positions.Single(p => p.Id == positionId);
        var (modules, paths) = Program(rejects, layout, spelling, host, positionId);
        var assembly = Load(modules, paths, $"{callee}/{layout}/{spelling}/{host}/{positionId}");

        // The answer, not only the compile: a cell that compiled on the base
        // and read the wrapper silently (#860 (c)) is told apart here.
        if (host == "function-body")
        {
            var bump = Function(assembly, "Rq.App", "AppFunctions", "Bump");
            var accepted = bump.Invoke(null, [2L])!;
            Assert.True((bool)Member(accepted, "IsOk"));
            Assert.Equal((long)position.Expected, Member(accepted, "Value"));
            if (rejects)
                Assert.True((bool)Member(bump.Invoke(null, [-1L])!, "IsError"));
            return;
        }

        var projection = Type(assembly, "Rq.App.CounterProjection");
        var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
        var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);
        var tick = Type(assembly, "Rq.App.Ev").GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;
        var step = apply.Invoke(null, [initial, tick.Invoke(null, [2L])])!;
        Assert.True((bool)Member(step, "IsOk"));
        Assert.Equal((long)position.Expected, Member(Member(step, "Value"), "Total"));
        if (rejects)
            Assert.True((bool)Member(apply.Invoke(null, [initial, tick.Invoke(null, [-1L])])!, "IsError"));
    }

    // -----------------------------------------------------------------
    // What the target DENOTES — the second grid (#634).
    //
    // The propagation map is keyed by bare name across the whole project, so a
    // name test alone claims every construct that wears call syntax. This grid
    // enumerates those constructs, each one carrying a NAME COLLISION with a
    // rejecting function, and asserts none of them is read as a rejecting call.
    //
    // The oracle is "no propagation emitted", because two of the four cells
    // The bare payload variant construction still cannot be judged by
    // compiling. Its pre-existing Roslyn codes remain pinned in both
    // directions, so a later lowering changes the cell explicitly.
    // -----------------------------------------------------------------

    /// <param name="Roslyn">The exact Roslyn error ids the cell produces today.
    /// Empty is clean — the propagation is the only thing that could break
    /// it.</param>
    public sealed record Denotation(
        string Id,
        IReadOnlyList<string> Sources,
        IReadOnlyList<string> Paths,
        IReadOnlyList<string> Roslyn,
        string Why);

    private const string CollidingRejector = """
        /// Refuses an empty marker.
        pure Colliding(s: String): Integer
          rejects E
          verify "reads a marker" {
            ("ff") == 255
            ("") rejects E.Bad
          }
        {
          if (s.length == 0) {
            reject E.Bad("empty");
          }
          return 255;
        }
        """;

    /// <summary>The intrinsic and variant cells put the colliding rejector in
    /// the SAME module, which is the strongest form: the name is visible, so
    /// the callee registry alone cannot decline it.</summary>
    private static IEnumerable<Denotation> Denotations()
    {
        yield return new Denotation("intrinsic-constructor",
            [$$"""
                module Dn.App

                {{ErrorDecl}}

                {{CollidingRejector.Replace("Colliding", "FromHex", StringComparison.Ordinal)}}

                /// Reads a fixed blob.
                pure Blob(n: Integer): Bytes
                  rejects E
                  verify "reads a blob" {
                    (1) == Bytes.FromHex("00ff")
                  }
                {
                  let b = Bytes.FromHex("00ff");
                  return b;
                }
                """],
            ["App.trulic"], [],
            "Bytes.FromHex is lowered by EmitCall as an intrinsic, not as a call to the visible FromHex");

        yield return new Denotation("variant-construction",
            [$$"""
                module Dn.App

                {{ErrorDecl}}

                /// A state.
                union U {
                  Idle
                  Ready(N: Integer)
                }

                {{CollidingRejector.Replace("Colliding(s: String)", "Ready(s: String)", StringComparison.Ordinal)}}

                /// Wraps a number.
                pure Wrap(n: Integer): U
                  rejects E
                  verify "wraps a number" {
                    (1) == U.Ready(1)
                  }
                {
                  let r = U.Ready(n);
                  return r;
                }
                """],
            ["App.trulic"], [],
            "U.Ready(n) is a payload variant construction, though a visible rejecting Ready shares the name");

        yield return new Denotation("alias-constructor",
            [Foreign("Quantity"), $$"""
                module Dn.App

                {{ErrorDecl}}

                /// A count.
                type Quantity: Integer

                /// Counts.
                pure Count(n: Integer): Quantity
                  rejects E
                  verify "counts" {
                    (5) == Quantity(5)
                  }
                {
                  let q = Quantity(5);
                  return q;
                }
                """],
            ["Foreign.trulic", "App.trulic"], [],
            "the local alias owns Quantity(5), so the binder lowers it to the validating factory rather than the imported rejecting function");

        yield return new Denotation("bare-variant-construction",
            [Foreign("Ready"), $$"""
                module Dn.App

                {{ErrorDecl}}

                /// A state.
                union U {
                  Idle
                  Ready(N: Integer)
                }

                /// Wraps a number.
                pure Wrap(n: Integer): U
                  rejects E
                  verify "wraps a number" {
                    (1) == U.Ready(1)
                  }
                {
                  let r: U = Ready(n);
                  return r;
                }
                """],
            ["Foreign.trulic", "App.trulic"], [],
            "a BARE payload variant construction takes its union from the annotated let (#1116) and emits U.Ready(n)");
    }

    /// <summary>A module the consumer never imports, carrying a rejecting
    /// function that occupies <paramref name="name"/> in the project-wide
    /// rejection map.</summary>
    private static string Foreign(string name) => $$"""
        module Dn.Foreign

        {{ErrorDecl}}

        /// Refuses negatives.
        pure {{name}}(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    public static IEnumerable<object[]> DenotationIds() =>
        Denotations().Select(d => new object[] { d.Id });

    [Theory]
    [MemberData(nameof(DenotationIds))]
    public void ACallShapeThatIsNotAFunctionCall_NeverGetsThePropagation(string id)
    {
        var cell = Denotations().Single(d => d.Id == id);
        var modules = cell.Sources.Select(TrulicParser.Parse).ToList();

        var analysis = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysis.Count == 0,
            $"{id}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysis.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, cell.Paths, config: null).ToList();

        // The propagation's temp is the one thing that says it fired. A cell
        // whose program does not compile for its own reason can be judged no
        // other way, and this observable still goes red — it did, on all four,
        // before the guards landed.
        var propagated = emitted
            .Where(e => e.SourceText.Contains("__trulic_r", StringComparison.Ordinal))
            .Select(e => e.HintName)
            .ToList();
        Assert.True(propagated.Count == 0,
            $"{id}: rejection propagation was emitted for a target that is not a function call "
            + $"({cell.Why}); it appears in: {string.Join(", ", propagated)}");

        var compilation = CSharpCompilation.Create(
            "Denotation_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();

        // Pinned in both directions: a clean cell that breaks fails here, and a
        // cell whose pre-existing break is fixed also fails, so the reason
        // recorded beside it has to be revisited rather than drifting.
        Assert.Equal(cell.Roslyn.OrderBy(code => code, StringComparer.Ordinal).ToList(), roslyn);
    }

    // -----------------------------------------------------------------
    // The callee is a real function, and TOTAL, but its bare name is also a
    // rejecting function's in a module this one never imports (#634).
    //
    // The rejection map the emitters thread in is keyed by bare name across the
    // PROJECT, so it answers for the foreign declaration. Both spellings ask the
    // visible-scope registry instead, which is the scope the call actually
    // resolves in (#704).
    // -----------------------------------------------------------------

    private const string ForeignRejectingNamesake = """
        module Cl.Foreign

        /// A failure.
        error E {
          Bad(Why: String)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    private const string TotalLib = """
        module Cl.Lib

        /// A failure.
        error E {
          Bad(Why: String)
        }

        /// Doubles a number.
        pure Risky(n: Integer): Integer
          verify "doubles a number" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    /// <summary>The consumer imports the TOTAL <c>Risky</c> and never imports
    /// the rejecting namesake, so the call resolves to a total callee and its
    /// value must be spliced unwrapped.</summary>
    private static string CollisionConsumer(string call) => $$"""
        module Cl.App

        import Cl.Lib

        /// Adds one to a doubled number.
        pure Bump(n: Integer): Integer
          rejects E
          verify "bumps a non-negative number" {
            (2) == 5
          }
        {
          let safe = {{call}}(n);
          return safe + 1;
        }
        """;

    [Theory]
    [InlineData("imported-bare", "Risky")]
    [InlineData("imported-path-qualified", "Cl.Lib.Risky")]
    public void AVisibleTotalCallee_IsNotWrappedByAForeignNamesakesRejection(string spelling, string call)
    {
        // Both spellings reach emit qualified — the rewriter qualifies every
        // imported callee — which is why the bare one is here too, and why both
        // were clean before this branch and broke on its first commit.
        var modules = new[] { ForeignRejectingNamesake, TotalLib, CollisionConsumer(call) }
            .Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["Foreign.trulic", "Lib.trulic", "App.trulic"],
            $"total callee under a foreign rejecting namesake ({spelling})");

        // Executed, not only compiled: the caller still rejects, so it returns a
        // Result either way, and only the value proves which callee was read.
        var bump = Function(assembly, "Cl.App", "AppFunctions", "Bump");
        var accepted = bump.Invoke(null, [-3L])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(-5L, Member(accepted, "Value"));
    }

    /// <summary>A module with a LOCAL <c>Risky</c> called bare, beside a
    /// foreign <c>Risky</c> it never imports. <paramref name="callee"/> is the
    /// local declaration, total or rejecting; <paramref name="body"/> places the
    /// call at a statement or inside an expression.</summary>
    private static string LocalNamesakeConsumer(string callee, string body) => $$"""
        module Cl.App

        /// A failure.
        error E {
          Bad(Why: String)
        }

        {{callee}}

        /// Adds one to a doubled number.
        pure Bump(n: Integer): Integer
          rejects E
          verify "bumps a non-negative number" {
            (2) == 5
          }
        {
          {{body}}
        }
        """;

    private const string LocalTotalRisky = """
        /// Doubles a number.
        pure Risky(n: Integer): Integer
          verify "doubles a number" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    private const string LocalRejectingRisky = """
        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    /// <summary>The foreign namesake rejects on a channel the caller cannot
    /// name, so a lookup that reads it declines the local callee's
    /// propagation. <c>Cl.Alien</c> sorts before <c>Cl.App</c>, so it wins the
    /// project-wide map's first-declaration lookup.</summary>
    private const string ForeignNamesakeOnAnotherChannel = """
        module Cl.Alien

        /// Another failure.
        error F {
          Worse(Why: String)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects F
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects F.Worse
          }
        {
          if (n < 0) {
            reject F.Worse("negative");
          }
          return n * 2;
        }
        """;

    /// <summary>
    /// A BARE call resolves in the module's own scope, so the foreign namesake
    /// earlier in the project must change nothing in either direction (#704):
    /// it must not wrap a total callee, and it must not hide a rejecting one.
    /// The statement rule and the operand hoist both read the answer. Only a
    /// function body is crossed: in other hosts the rewriter qualifies a
    /// same-module callee, which the qualified cells cover.
    /// </summary>
    [Theory]
    [InlineData("local-total/statement", false, "let safe = Risky(n);\n  return safe + 1;")]
    [InlineData("local-total/operand", false, "return Risky(n) + 1;")]
    [InlineData("local-rejecting/statement", true, "let safe = Risky(n);\n  return safe + 1;")]
    [InlineData("local-rejecting/operand", true, "return Risky(n) + 1;")]
    public void ALocalBareCallee_IsReadInItsOwnScope_NotAForeignNamesake(
        string spelling, bool rejects, string body)
    {
        var foreign = rejects ? ForeignNamesakeOnAnotherChannel : ForeignRejectingNamesake;
        var app = LocalNamesakeConsumer(rejects ? LocalRejectingRisky : LocalTotalRisky, body);
        var modules = new[] { foreign, app }.Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["Foreign.trulic", "App.trulic"],
            $"local bare callee under a foreign namesake ({spelling})");

        var bump = Function(assembly, "Cl.App", "AppFunctions", "Bump");
        var accepted = bump.Invoke(null, [2L])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(5L, Member(accepted, "Value"));

        var negative = bump.Invoke(null, [-3L])!;
        if (rejects)
        {
            Assert.True((bool)Member(negative, "IsError"));
        }
        else
        {
            Assert.True((bool)Member(negative, "IsOk"));
            Assert.Equal(-5L, Member(negative, "Value"));
        }
    }

    // -----------------------------------------------------------------
    // WHICH error declaration — the channel-identity grid.
    //
    // The emitted C# spells an error type unqualified, so the name alone is not
    // an identity. Two modules may each declare `error E`. Handing one's value
    // into the other's channel is CS1503. What decides it is the DECLARING
    // MODULE of the type each side names, resolved in that side's own scope.
    //
    // Both the ANALYSIS and the EMIT answer are cells here, and the two must
    // agree. A foreign channel has no compiling form in either direction. So
    // analysis refuses it (#714) and the emitter declines the
    // propagation.
    //
    // The two directions are one `import` line apart. A name-collision test
    // cannot separate them. The first three cells all have two visible domains
    // called `E`, and all three must propagate.
    //
    // The axis is the ROUTE each side takes to its declaration: declared here,
    // selectively imported, imported unfiltered, imported under an alias, or
    // imported by a third module. It is crossed with the HOST — a function body
    // or a projection handler — which is where the type checker asks the
    // question twice.
    // -----------------------------------------------------------------

    /// <summary>The error neither the caller nor the callee declares: both
    /// import it, so the channel's owner is a module outside the call.</summary>
    private const string SharedErrorSource = """
        module Cx.Err

        /// The failure both sides speak.
        error E {
          Bad(Why: String)
        }
        """;

    /// <summary>The library that owns its channel: a <c>Cx.Lib.E</c> nothing
    /// outside Cx.Lib can name.</summary>
    private const string LibWithItsOwnError = """
        module Cx.Lib

        /// A failure.
        error E {
          Bad(Why: String)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    private const string NoiseSource = """
        module Cx.Noise

        /// An unrelated failure that happens to share the name.
        error E {
          Oops(Msg: String)
        }

        /// A shape the app actually uses.
        shape Marker {
          Tag: String
        }
        """;

    /// <summary>The union-shaped noise module: a domain named <c>E</c> that
    /// could never be an error channel at all.</summary>
    private const string NoiseUnionSource = """
        module Cx.Noise

        /// An unrelated union that happens to share the name.
        union E {
          Oops
        }

        /// A shape the app actually uses.
        shape Marker {
          Tag: String
        }
        """;

    /// <summary>The app owns its error, its rejecting function and the
    /// projection that calls it: one channel throughout, whatever else is in
    /// scope.</summary>
    private static string LocalChannelApp(string importLine) => $$"""
        module Cx.App
        {{importLine}}
        /// The app's own failure.
        error E {
          Bad(Why: String)
        }

        /// Events the ledger folds.
        union Ev {
          Tick(N: Integer)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }

        /// The folded total.
        shape Ledger {
          Total: Integer
        }

        projection Ledger handles Ev rejects E {
          init {
            Total: 0,
          }

          when Tick(evt) {
            let d = Risky(evt.N);
            return state with { Total: state.Total + d };
          }

          verify "adds a doubled tick" {
            [
              Ev.Tick { N: 2 },
            ] is { Total: 4 }
          }
        }
        """;

    /// <summary>
    /// One channel-identity cell. <paramref name="Analysis"/> is the diagnostic
    /// codes analysis reports, EMPTY by default: a cell whose two
    /// sides name one declaration is a legal program. A foreign channel is
    /// ill-typed and no emit of it compiles in either direction, so analysis
    /// refuses it (#714) — and the emit expectations stay beside the refusal
    /// rather than being replaced by it, because the emitter must still decline
    /// the propagation for a caller that reaches codegen another way.
    /// </summary>
    public sealed record ChannelCell(
        string Id,
        IReadOnlyList<string> Sources,
        IReadOnlyList<string> Paths,
        bool Propagates,
        IReadOnlyList<string> Analysis,
        IReadOnlyList<string> Roslyn,
        string Why);

    /// <summary>
    /// The pair that reaches Cx.Err's one declaration by the import spelling
    /// each side is given. The ROUTE is the axis: a selective list, an
    /// unfiltered import and an aliased import all bind the same declaration,
    /// and the answer must not move with the spelling.
    /// <para>
    /// Trulic has no re-export to cross here — an import resolves against the
    /// source module's OWN declarations only (#469) — so "the callee imports its
    /// error" below is the whole of the indirection this axis can carry.
    /// </para>
    /// </summary>
    private static string[] SharedErrorPair(string libImport, string appImport) =>
        [SharedErrorSource, $$"""
            module Cx.Lib

            {{libImport}}

            /// Refuses negatives.
            pure Risky(n: Integer): Integer
              rejects E
              verify "doubles a non-negative number" {
                (2) == 4
                (-1) rejects E.Bad
              }
            {
              if (n < 0) {
                reject E.Bad("negative");
              }
              return n * 2;
            }
            """, $$"""
            module Cx.App

            {{appImport}}
            import Cx.Lib { Risky }

            /// Adds one to a doubled number.
            pure Bump(n: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
              }
            {
              let safe = Lib.Risky(n);
              return safe + 1;
            }
            """];

    private static IEnumerable<ChannelCell> ChannelCells()
    {
        yield return new ChannelCell("same-channel/no-other-module",
            [LocalChannelApp("")], ["App.trulic"], true, [], [],
            "one module, one E: the caller and the callee name the same declaration");

        yield return new ChannelCell("same-channel/an-import-declares-the-name",
            [NoiseSource, LocalChannelApp("\nimport Cx.Noise { Marker }\n")],
            ["Noise.trulic", "App.trulic"], true, [], [],
            "the import selects Marker only, so Cx.Noise.E is not even nameable here — "
            + "and the call is between two declarations that ARE the same either way");

        yield return new ChannelCell("same-channel/an-import-declares-a-union-of-the-name",
            [NoiseUnionSource, LocalChannelApp("\nimport Cx.Noise { Marker }\n")],
            ["Noise.trulic", "App.trulic"], true, [], [],
            "a union can never be an error channel, so its name cannot bear on this at all");

        // The cell that makes the caller's index ORDER observable. Every other
        // same-channel cell has the caller DECLARE its channel, and a module's
        // own declarations come first, so first-wins hides which imports
        // contribute at all. Here the caller's channel is IMPORTED, and an
        // earlier import declares a namesake its type list HIDES — so the
        // selective filter is the only thing keeping Cx.Noise.E out of the
        // index. Drop it and the caller's `E` resolves to the namesake, one
        // import too early, and a legal program takes a false TRULIC2028.
        //
        // Measured: with `honorSelectiveImports: false` in TypeChecker.DomainsOf
        // — a one-argument slip — every other cell in this grid and both full
        // suites stay green, and only this cell fails.
        yield return new ChannelCell("same-channel/an-earlier-import-hides-a-namesake",
            [SharedErrorSource, NoiseSource, """
                module Cx.Lib

                import Cx.Err { E }

                /// Refuses negatives.
                pure Risky(n: Integer): Integer
                  rejects E
                  verify "doubles a non-negative number" {
                    (2) == 4
                    (-1) rejects E.Bad
                  }
                {
                  if (n < 0) {
                    reject E.Bad("negative");
                  }
                  return n * 2;
                }
                """, """
                module Cx.App

                import Cx.Noise { Marker }
                import Cx.Err { E }
                import Cx.Lib { Risky }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Err.trulic", "Noise.trulic", "Lib.trulic", "App.trulic"], true, [],
            [],
            "the import list hides Cx.Noise.E, so both sides still resolve E to Cx.Err.E — "
            + "the caller's channel is imported, so nothing of its own shadows the namesake. "
            + "The emitted channel carries the binder-resolved declaration identity, so the "
            + "hidden namesake cannot capture it in C#. Probe "
            + "718-namespace-using-ignores-import-list holds that classification");

        // The channel neither side declares. Both name Cx.Err.E, so the
        // declaring module is a THIRD one — the shape a caller-scope test
        // cannot reach.
        yield return new ChannelCell("same-channel/both-sides-import-a-third-modules-error",
            [SharedErrorSource, """
                module Cx.Lib

                import Cx.Err { E }

                /// Refuses negatives.
                pure Risky(n: Integer): Integer
                  rejects E
                  verify "doubles a non-negative number" {
                    (2) == 4
                    (-1) rejects E.Bad
                  }
                {
                  if (n < 0) {
                    reject E.Bad("negative");
                  }
                  return n * 2;
                }
                """, """
                module Cx.App

                import Cx.Err { E }
                import Cx.Lib { Risky }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Err.trulic", "Lib.trulic", "App.trulic"], true, [], [],
            "one declaration in a third module: neither side owns the channel, and both resolve "
            + "to Cx.Err.E");

        // The same shape one hop longer: the callee's own callee owns nothing
        // either. A rule reading only the immediate callee's module would still
        // pass the cell above and fail here.
        yield return new ChannelCell("same-channel/a-three-module-chain-shares-one-error",
            [SharedErrorSource, """
                module Cx.Mid

                import Cx.Err { E }

                /// Refuses negatives.
                pure Inner(n: Integer): Integer
                  rejects E
                  verify "doubles a non-negative number" {
                    (2) == 4
                    (-1) rejects E.Bad
                  }
                {
                  if (n < 0) {
                    reject E.Bad("negative");
                  }
                  return n * 2;
                }
                """, """
                module Cx.Lib

                import Cx.Err { E }
                import Cx.Mid { Inner }

                /// Doubles through the inner function.
                pure Risky(n: Integer): Integer
                  rejects E
                  verify "doubles a non-negative number" {
                    (2) == 4
                    (-1) rejects E.Bad
                  }
                {
                  let inner = Mid.Inner(n);
                  return inner;
                }
                """, """
                module Cx.App

                import Cx.Err { E }
                import Cx.Lib { Risky }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Err.trulic", "Mid.trulic", "Lib.trulic", "App.trulic"], true, [], [],
            "every hop resolves E in its own scope and reaches the same declaration, so the "
            + "propagation composes along the chain");

        yield return new ChannelCell("foreign-channel/two-modules-declare-the-name",
            [LibWithItsOwnError, """
                module Cx.App

                import Cx.Lib { Risky }

                /// A different failure that shares the name.
                error E {
                  Bad(Why: String)
                }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Lib.trulic", "App.trulic"], false, ["TRULIC2028"], ["CS0029"],
            "Cx.Lib.E cannot travel a Cx.App.E channel; no propagation is correct, so the "
            + "declined shape (`safe`, declared at the success type, is given the Result) is what the program keeps");

        yield return new ChannelCell("foreign-channel/the-callee-imports-its-error",
            ["""
                module Cx.Mid

                /// The error the library actually rejects with.
                error E {
                  Bad(Why: String)
                }
                """, """
                module Cx.Lib

                import Cx.Mid { E }

                /// Refuses negatives.
                pure Risky(n: Integer): Integer
                  rejects E
                  verify "doubles a non-negative number" {
                    (2) == 4
                    (-1) rejects E.Bad
                  }
                {
                  if (n < 0) {
                    reject E.Bad("negative");
                  }
                  return n * 2;
                }
                """, """
                module Cx.App

                import Cx.Lib { Risky }

                /// The app's own failure, sharing the name with Cx.Mid.E.
                error E {
                  Bad(Why: String)
                }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Mid.trulic", "Lib.trulic", "App.trulic"], false, ["TRULIC2028"], ["CS0029"],
            "the callee's channel is Cx.Mid.E, which the caller's scope never sees — imports "
            + "are not transitive, so only the CALLEE's scope can name what it rejects with");

        yield return new ChannelCell("same-channel/an-unfiltered-import-brings-the-error",
            SharedErrorPair("import Cx.Err", "import Cx.Err"),
            ["Err.trulic", "Lib.trulic", "App.trulic"], true, [], [],
            "an import with no type list binds the same declaration a selective one does");

        yield return new ChannelCell("same-channel/each-side-imports-the-error-differently",
            SharedErrorPair("import Cx.Err { E }", "import Cx.Err as Fault"),
            ["Err.trulic", "Lib.trulic", "App.trulic"], true, [], [],
            "a selective import on one side and an aliased one on the other: two routes, one "
            + "declaration, so the channel is shared and the propagation stands");

        // The mirror of `the-callee-imports-its-error`: this time the CALLER's
        // channel is the imported one. A rule that resolves only the callee in
        // its own scope, and the caller wherever it stands, passes one of these
        // two and fails the other.
        yield return new ChannelCell("foreign-channel/the-caller-imports-a-third-modules-error",
            [SharedErrorSource, LibWithItsOwnError, """
                module Cx.App

                import Cx.Err { E }
                import Cx.Lib { Risky }

                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 5
                  }
                {
                  let safe = Lib.Risky(n);
                  return safe + 1;
                }
                """],
            ["Err.trulic", "Lib.trulic", "App.trulic"], false,
            ["TRULIC2028"], ["CS0029"],
            "the caller's channel is Cx.Err.E and the callee's is Cx.Lib.E; the shared spelling "
            + "is all the two have in common. The qualified emitted channels retain the semantic "
            + "CS0029 without adding namespace ambiguity to the refused program");

        // The other host. A projection handler folds through the same emitter
        // and takes the same refusal, and it is the host where the type checker
        // asks the question in a second place.
        yield return new ChannelCell("foreign-channel/a-projection-handler-calls-a-namesake",
            [LibWithItsOwnError, """
                module Cx.App

                import Cx.Lib { Risky }

                /// A different failure that shares the name.
                error E {
                  Bad(Why: String)
                }

                /// Events the ledger folds.
                union Ev {
                  Tick(N: Integer)
                }

                /// The folded total.
                shape Ledger {
                  Total: Integer
                }

                projection Ledger handles Ev rejects E {
                  init {
                    Total: 0,
                  }

                  when Tick(evt) {
                    let d = Lib.Risky(evt.N);
                    return state with { Total: state.Total + d };
                  }

                  verify "adds a doubled tick" {
                    [
                      Ev.Tick { N: 2 },
                    ] is { Total: 4 }
                  }
                }
                """],
            ["Lib.trulic", "App.trulic"], false, ["TRULIC2028"], ["CS0029"],
            "a handler's channel is the projection's, and Cx.Lib.E is not it");

        // The REMEDY the refusal names, and the reason TRULIC2028 is a
        // diagnostic rather than a dead end. `docs/language-reference.md` §4.2
        // tells an author to handle the rejection with `match` instead of
        // propagating it; this cell is what says that advice compiles. A
        // handled call raises no compatibility obligation at all, so the two
        // channels may differ freely.
        yield return new ChannelCell("foreign-channel/handled-by-match-is-legal",
            [LibWithItsOwnError, """
                module Cx.App

                import Cx.Lib { Risky }

                /// A different failure that shares the name.
                error E {
                  Bad(Why: String)
                }

                /// Adds one to a number, handling the library's failure.
                pure Bump(n: Integer): Integer
                  rejects E
                  verify "bumps a non-negative number" {
                    (2) == 1
                  }
                {
                  let safe = match Lib.Risky(n) {
                    _ => 0
                  };
                  return safe + 1;
                }
                """],
            ["Lib.trulic", "App.trulic"], false, [], [],
            "the call is handled, so no channel comparison happens and the program is legal — "
            + "the remedy TRULIC2028's message names");
    }

    public static IEnumerable<object[]> ChannelCellIds() =>
        ChannelCells().Select(c => new object[] { c.Id });

    [Theory]
    [MemberData(nameof(ChannelCellIds))]
    public void ThePropagationFollowsTheErrorDeclaration_NotItsName(string id)
    {
        var cell = ChannelCells().Single(c => c.Id == id);
        var modules = cell.Sources.Select(TrulicParser.Parse).ToList();

        var analysis = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        // A same-channel cell is a legal program, so its expectation is empty.
        // A foreign-channel cell is ill-typed and analysis says so (#714)
        // — asserted as the EXACT code list, so a refusal that arrives for a
        // second, unrelated reason cannot pass for this one.
        Assert.Equal(
            cell.Analysis.OrderBy(code => code, StringComparer.Ordinal).ToList(),
            analysis.Select(d => d.Code).OrderBy(code => code, StringComparer.Ordinal).ToList());

        var emitted = CodeGenPipeline.EmitProject(modules, cell.Paths, config: null).ToList();
        var propagated = emitted.Any(e => e.SourceText.Contains("__trulic_r", StringComparison.Ordinal));
        Assert.True(propagated == cell.Propagates,
            $"{id}: expected the propagation to {(cell.Propagates ? "fire" : "decline")} — {cell.Why}");

        var compilation = CSharpCompilation.Create(
            "ErrorChannel_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();

        // Both directions. A declining cell has no compiling form — a caller
        // cannot carry a foreign error type — so its ids are pinned rather than
        // endorsed. They stay pinned BESIDE the analysis refusal: the refusal is
        // what the author sees, and this line is what the emitter must keep
        // doing for a caller that reaches codegen without it.
        //
        // ONE cell pairs Roslyn ids with a CLEAN analysis rather than a refusal:
        // `same-channel/an-earlier-import-hides-a-namesake` is a legal program
        // whose emit does not compile. That is #719 — a namespace-wide `using`
        // ignoring the import list — a distinct cause from anything this grid
        // tests, filed with a probe of its own, and reachable in production
        // until it is fixed.
        Assert.Equal(cell.Roslyn.OrderBy(code => code, StringComparer.Ordinal).ToList(), roslyn);
    }

    /// <summary>
    /// The propagating half of the grid, executed: the fold must both carry a
    /// rejection out and keep folding when there is none. Compiling only shows
    /// the shape typechecks, not that the right channel was used.
    /// </summary>
    [Fact]
    public void ALocalChannel_FoldsAndRejects_WithAnUnrelatedImportInScope()
    {
        var modules = new[] { NoiseSource, LocalChannelApp("\nimport Cx.Noise { Marker }\n") }
            .Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["Noise.trulic", "App.trulic"],
            "a local error channel with an unrelated same-named import in scope");

        var projection = Type(assembly, "Cx.App.LedgerProjection");
        var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
        var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);
        var tick = Type(assembly, "Cx.App.Ev")
            .GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;

        var accepted = apply.Invoke(null, [initial, tick.Invoke(null, [3L])])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(6L, Member(Member(accepted, "Value"), "Total"));

        var rejected = apply.Invoke(null, [initial, tick.Invoke(null, [-1L])])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal("negative", Member(Member(rejected, "Error"), "Why"));
    }

    // -----------------------------------------------------------------
    // A built-in type name in front of a call target.
    //
    // The propagation declines a call the emitter lowers as an intrinsic, and
    // over-declining is the costly direction: it drops the propagation from a
    // call that denotes a real rejecting function, which is #634 again. What
    // makes that safe is the lookup, not the language — the intrinsic
    // constructors are keyed by the whole two-segment target, so a member the
    // lowering does not carry stays an ordinary call whatever heads it.
    //
    // The cells below are a sample of the surrounding terrain, not a proof
    // about it: some spellings are refused by the parser, and the ones that are
    // accepted arrive at emit already rewritten. Each can go red on its own
    // terms — a name becoming legal, or the rewriter ceasing to qualify.
    // -----------------------------------------------------------------

    private const string RejectingCallee = """
        /// A failure.
        error E {
          Bad(Why: String)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    public static IEnumerable<object[]> ReservedNamePositions() =>
    [
        ["a module name", "module List\n"],
        ["a module path segment", "module Hd.List\n"],
        ["an import alias", "module Hd.A\n\nimport Hd.Lib as List\n"],
        ["a shape name", "module Hd.A\n\nshape List {\n  N: Integer\n}\n"],
        ["a parameter name", $"module Hd.A\n\n{RejectingCallee}\n\npure F(List: Integer): Integer {{\n  return 1;\n}}\n"],
        ["a let binding", $"module Hd.A\n\n{RejectingCallee}\n\npure F(n: Integer): Integer {{\n  let Bytes = n;\n  return Bytes;\n}}\n"],
    ];

    /// <summary>
    /// Six positions where the parser refuses a built-in type name, so no such
    /// spelling reaches emit as a call-target head through them.
    /// <para>
    /// This SAMPLES; it does not cover. A built-in name is accepted in other
    /// declaration positions — <c>Bytes</c> names a union, error, shape,
    /// entity, alias, trait or function quite happily — so read no general
    /// claim into a green run here. The guard does not rest on this: the
    /// intrinsic lookup is keyed by the whole two-segment target, so a member
    /// the lowering does not carry stays an ordinary call whatever heads it.
    /// These cells only pin that the sampled positions keep refusing, since a
    /// change there would put new spellings in front of the guard.
    /// </para>
    /// <para>
    /// The refusal MESSAGE is deliberately not asserted. Rendered parser
    /// messages are snapshot-locked under <c>MessageSnapshots/</c> and
    /// <c>samples/bad/expected/</c> and are re-accepted with
    /// <c>UPDATE_GOLDENS=1</c>; a second hand-written copy here would not be,
    /// and a deliberate reword would fail this test with a message pointing at
    /// unrelated code.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ReservedNamePositions))]
    public void ABuiltInTypeName_IsRefusedIn(string position, string source)
    {
        var thrown = Record.Exception(() => TrulicParser.Parse(source));
        Assert.True(thrown is ParseException,
            $"A built-in type name was accepted as {position}. If the language now allows it, "
            + "such a head can reach emit and the intrinsic guard in ExpressionEmitter must be "
            + $"re-measured against #634. Got: {thrown?.GetType().Name ?? "no exception"}");
    }

    /// <summary>
    /// An import aliased to a built-in type name still propagates: the rewriter
    /// qualifies the call into the imported module's functions class, so the
    /// head the guard meets is that class, not <c>Bytes</c>. Executed, because
    /// compiling alone would not show which callee was read.
    /// </summary>
    [Theory]
    [InlineData("function-body")]
    [InlineData("projection-handler")]
    public void AnImportAliasedToABuiltInTypeName_KeepsItsPropagation(string host)
    {
        var lib = $"""
            module Hd.Lib

            {RejectingCallee}
            """;
        var app = host == "function-body"
            ? """
              module Hd.App

              import Hd.Lib as Bytes

              /// Adds one to a doubled number.
              pure Bump(n: Integer): Integer
                rejects E
                verify "bumps a non-negative number" {
                  (2) == 5
                }
              {
                let safe = Bytes.Risky(n);
                return safe + 1;
              }
              """
            : """
              module Hd.App

              import Hd.Lib as Bytes

              /// A running total.
              shape Counter {
                Total: Integer
              }

              /// An input event.
              union Ev {
                Tick(G: Integer)
              }

              projection Counter handles Ev rejects E {
                init {
                  Total: 0,
                }

                when Tick(evt) {
                  let safe = Bytes.Risky(evt.G);
                  return Counter { Total: state.Total + safe };
                }

                verify "adds the doubled payload" {
                  [
                    Ev.Tick { G: 2 },
                  ] is { Total: 4 }
                }
              }
              """;

        var modules = new[] { lib, app }.Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["Lib.trulic", "App.trulic"],
            $"a call through an import aliased to `Bytes` ({host})");

        if (host == "function-body")
        {
            var bump = Function(assembly, "Hd.App", "AppFunctions", "Bump");
            var rejected = bump.Invoke(null, [-1L])!;
            Assert.True((bool)Member(rejected, "IsError"));
            Assert.Equal("negative", Member(Member(rejected, "Error"), "Why"));
            Assert.Equal(7L, Member(bump.Invoke(null, [3L])!, "Value"));
            return;
        }

        var projection = Type(assembly, "Hd.App.CounterProjection");
        var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
        var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);
        var tick = Type(assembly, "Hd.App.Ev")
            .GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;

        var rejectedStep = apply.Invoke(null, [initial, tick.Invoke(null, [-1L])])!;
        Assert.True((bool)Member(rejectedStep, "IsError"));
        Assert.Equal("negative", Member(Member(rejectedStep, "Error"), "Why"));

        var acceptedStep = apply.Invoke(null, [initial, tick.Invoke(null, [3L])])!;
        Assert.True((bool)Member(acceptedStep, "IsOk"));
        Assert.Equal(6L, Member(Member(acceptedStep, "Value"), "Total"));
    }

    /// <summary>
    /// A value spelled like a built-in type name (less its case: a value name
    /// starts lowercase, #1241 D16) reaches a call target only through UFCS,
    /// and the rewriter lowers that to a BARE call before emit — so it never
    /// presents as <c>Bytes.Risky</c> either. The call on a value is typed by
    /// the callee's success type wherever it stands, a <c>let</c> or an
    /// operand: the hoist that unwraps it declared <c>Result&lt;var, E&gt;</c>
    /// (CS0825) once the value was lowercase, which is now the only spelling.
    /// </summary>
    [Theory]
    [InlineData("let safe = bytes.Risky();\n  return safe + 1;")]
    [InlineData("return bytes.Risky() + 1;")]
    public void AParameterNamedLikeABuiltInType_KeepsItsPropagation(string body)
    {
        var modules = new[] { $$"""
            module Hd.App2

            {{RejectingCallee}}

            /// Adds one to a doubled number.
            pure Bump(bytes: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
              }
            {
              {{body}}
            }
            """ }.Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["App2.trulic"], "a UFCS call on a parameter named `bytes`");

        var bump = Function(assembly, "Hd.App2", "App2Functions", "Bump");
        var rejected = bump.Invoke(null, [-1L])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal(7L, Member(bump.Invoke(null, [3L])!, "Value"));
    }

    /// <summary>
    /// Compiling is not the whole claim: a propagation that fires must actually
    /// carry the callee's rejection out of the caller, and one that must not
    /// fire must leave the value unwrapped. Both are executed against the
    /// spelling the issue reports — an import-qualified call to a rejecting
    /// callee — in each host.
    /// </summary>
    [Fact]
    public void TheImportQualifiedRejection_FlowsOutOfAFunctionBody()
    {
        var (modules, paths) = Program(rejects: true, "plain-import", "Rq.Lib", "function-body", "let-value");
        var assembly = Load(modules, paths, "rejection out of a function body");

        var bump = Function(assembly, "Rq.App", "AppFunctions", "Bump");
        var rejected = bump.Invoke(null, [-1L])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal("negative", Member(Member(rejected, "Error"), "Why"));

        var accepted = bump.Invoke(null, [3L])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(7L, Member(accepted, "Value"));
    }

    [Fact]
    public void TheImportQualifiedRejection_FlowsOutOfAProjectionHandler()
    {
        var (modules, paths) = Program(rejects: true, "plain-import", "Rq.Lib", "projection-handler", "let-value");
        var assembly = Load(modules, paths, "rejection out of a projection handler");

        var projection = Type(assembly, "Rq.App.CounterProjection");
        var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
        var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);

        var rejected = apply.Invoke(null, [initial, Tick(assembly, -1L)])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal("negative", Member(Member(rejected, "Error"), "Why"));

        var accepted = apply.Invoke(null, [initial, Tick(assembly, 3L)])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        // The let-value position adds one to the doubled payload.
        Assert.Equal(7L, Member(Member(accepted, "Value"), "Total"));
    }

    /// <summary>
    /// The other side of the rejects axis, executed: a qualified call to a
    /// TOTAL callee returns its value directly, so the caller must splice it
    /// unwrapped. A propagation that fired here would not compile — this pins
    /// the answer as well as the shape.
    /// </summary>
    [Fact]
    public void AQualifiedCallToATotalCallee_KeepsItsValueUnwrapped()
    {
        var (modules, paths) = Program(rejects: false, "plain-import", "Rq.Lib", "function-body", "let-value");
        var assembly = Load(modules, paths, "qualified call to a total callee");

        var bump = Function(assembly, "Rq.App", "AppFunctions", "Bump");
        var accepted = bump.Invoke(null, [3L])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(7L, Member(accepted, "Value"));
    }

    // -----------------------------------------------------------------
    // Harness
    // -----------------------------------------------------------------

    private static CSharpCompilation Compile(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths, string what)
    {
        // The claim is "a program analysis accepts", so pin the premise
        // before asserting anything about the emit.
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "QualifiedRejectingCall_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0,
            $"{what}: the emitted project does not compile:\n" + string.Join(
                Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
        return compilation;
    }

    private static Assembly Load(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths, string what)
    {
        var compilation = Compile(modules, paths, what);
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success,
            $"{what}: emit failed:\n" + string.Join(
                Environment.NewLine, result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Id}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }

    private static Type Type(Assembly assembly, string fullName) =>
        assembly.GetType(fullName)
        ?? throw new InvalidOperationException($"Type '{fullName}' not found in the emitted assembly");

    private static MethodInfo Function(
        Assembly assembly, string ns, string className, string name) =>
        Type(assembly, $"{ns}.{className}")
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Method '{name}' not found on '{ns}.{className}'");

    private static object Tick(Assembly assembly, long payload) =>
        Type(assembly, "Rq.App.Ev")
            .GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [payload])!;

    private static object Member(object instance, string name)
    {
        var type = instance.GetType();
        return (type.GetProperty(name)?.GetValue(instance)
                ?? type.GetField(name)?.GetValue(instance))
               ?? throw new InvalidOperationException(
                   $"'{name}' is not a readable member of '{type.FullName}'");
    }
}
