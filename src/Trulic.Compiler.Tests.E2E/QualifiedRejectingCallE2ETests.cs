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
/// The propagation used to require a bare <c>IdentifierExpr</c> target, so a
/// call the lowering had QUALIFIED missed it and spliced a
/// <c>Result&lt;T,E&gt;</c> where the unwrapped value belongs — C# that does not
/// compile after a clean <c>compile check</c>. A qualified target reaches emit
/// two ways: the author writes the import qualifier
/// (<c>Rq.Lib.Risky(n)</c>), or <c>UfcsRewriter</c> qualifies the call into an
/// emitted functions class, which it does for EVERY imported callee and for a
/// same-module callee inside a projection handler.
/// </para>
/// <para>
/// The grid below is derived from its axes — callee rejects or not, call
/// spelling, and host — so a new value of any axis crosses the others
/// automatically. Clean is the default: every cell must analyse clean AND
/// compile under Roslyn. The rejects axis is what makes the grid two-sided: a
/// total callee must NOT be wrapped, which is the over-fire the propagation
/// could trade for the fix.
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

    /// <summary>The caller: a rejecting function body, or a rejecting
    /// projection handler. Both lower through <c>ExpressionEmitter.EmitBlock</c>
    /// with the same rejection context, and only the handler's same-module call
    /// gets qualified into the functions class.</summary>
    private static string Host(string host, string call) => host switch
    {
        "function-body" => $$"""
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
                let safe = {{call}}(evt.G);
                return Counter { Total: state.Total + safe };
              }

              verify "adds the doubled payload" {
                [
                  Ev.Tick { G: 2 },
                ] is { Total: 4 }
              }
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host"),
    };

    /// <summary>
    /// The call spellings, with the module layout each one needs. A same-module
    /// callee has no qualified spelling to write — its qualifier appears only
    /// after the lowering rewrites it — so that axis value carries the bare
    /// call alone.
    /// </summary>
    private static readonly (string Axis, bool Imported, string Call)[] Spellings =
    [
        ("same-module-bare", false, "Risky"),
        ("imported-bare", true, "Risky"),
        ("imported-short-qualified", true, "Lib.Risky"),
        ("imported-path-qualified", true, "Rq.Lib.Risky"),
    ];

    private static readonly string[] Hosts = ["function-body", "projection-handler"];

    public static IEnumerable<object[]> Cells()
    {
        foreach (var rejects in new[] { true, false })
            foreach (var (axis, _, _) in Spellings)
                foreach (var host in Hosts)
                    yield return [rejects ? "rejecting-callee" : "total-callee", axis, host];
    }

    private static (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<string> Paths) Program(
        bool rejects, string spelling, string host)
    {
        var (_, imported, call) = Spellings.Single(s => s.Axis == spelling);
        if (!imported)
        {
            var single = $"""
                module Rq.App

                {ErrorDecl}

                {Callee(rejects)}

                {Host(host, call)}
                """;
            return ([TrulicParser.Parse(single)], ["App.trulic"]);
        }

        var lib = $"""
            module Rq.Lib

            {ErrorDecl}

            {Callee(rejects)}
            """;
        var app = $"""
            module Rq.App

            import Rq.Lib

            {Host(host, call)}
            """;
        return ([TrulicParser.Parse(lib), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"]);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCallSpelling_EmitsCompilableCSharp(string callee, string spelling, string host)
    {
        var (modules, paths) = Program(callee == "rejecting-callee", spelling, host);
        Compile(modules, paths, $"{callee}/{spelling}/{host}");
    }

    // -----------------------------------------------------------------
    // What the target DENOTES — the second grid (#634 review).
    //
    // The propagation map is keyed by bare name across the whole project, so a
    // name test alone claims every construct that wears call syntax. This grid
    // enumerates those constructs, each one carrying a NAME COLLISION with a
    // rejecting function, and asserts none of them is read as a rejecting call.
    //
    // The oracle is "no propagation emitted", because two of the four cells
    // cannot be judged by compiling: an alias constructor and a bare payload
    // variant construction do not lower at all today, with no rejecting
    // namesake anywhere and no `rejects` context. Their pre-existing Roslyn
    // codes are pinned in BOTH directions, so if either lowering is fixed this
    // test fails and the cell is re-classified rather than silently absorbing
    // the change.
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
            ["Foreign.trulic", "App.trulic"], ["CS1955", "CS1955"],
            "an alias constructor never lowers to `new Quantity(5)` — pre-existing, see probes/638-builtin-name-shadowed-by-alias and #661");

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
                  let r = Ready(n);
                  return r;
                }
                """],
            ["Foreign.trulic", "App.trulic"], ["CS0103"],
            "a BARE payload variant construction emits unlowered — pre-existing, reproduces with no rejecting namesake at all");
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
    // rejecting function's in a module this one never imports (#634 review).
    //
    // The rejection map the emitters thread in is keyed by bare name across the
    // PROJECT, so it answers for the foreign declaration. A qualified target now
    // asks the visible-scope registry instead, which is the scope the call
    // actually resolves in. The bare spelling still reads the project-wide map;
    // that half is #704 and is skip-pinned below.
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

    // -----------------------------------------------------------------
    // Can a built-in type name HEAD a call target that denotes a function?
    //
    // The propagation declines a call the emitter lowers as an intrinsic. That
    // decline is only safe while `List.X` / `Bytes.X` cannot also name a real
    // function — over-declining drops the propagation, which is #634 again. The
    // constructor lookup is keyed by the whole two-segment target so a member
    // outside the table stays an ordinary call; these cells pin the surrounding
    // claim, which is the language's, not the emitter's.
    //
    // Every route measured below either fails to PARSE, or is rewritten before
    // emit so the propagation fires. Both halves can go red: the parser
    // admitting one of these names, or the rewriter ceasing to qualify, fails
    // this test and puts the guard's assumption back on the table.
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
        ["a module name", "module List\n", "expected a name to name the module"],
        ["a module path segment", "module Hd.List\n", "expected a name after `.`"],
        ["an import alias", "module Hd.A\n\nimport Hd.Lib as List\n", "expected a name after `as`"],
        ["a shape name", "module Hd.A\n\nshape List {\n  N: Integer\n}\n", "expected a name after `shape`"],
        ["a parameter name", $"module Hd.A\n\n{RejectingCallee}\n\npure F(List: Integer): Integer {{\n  return 1;\n}}\n",
            "expected a parameter name"],
        ["a let binding", $"module Hd.A\n\n{RejectingCallee}\n\npure F(n: Integer): Integer {{\n  let Bytes = n;\n  return Bytes;\n}}\n",
            "expected an identifier after `let`"],
    ];

    /// <summary>
    /// The name positions that would let a built-in type name reach emit as a
    /// call-target head are refused by the PARSER, each with the message quoted
    /// beside it — so the emitter never has to tell such a target apart from a
    /// real intrinsic.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReservedNamePositions))]
    public void ABuiltInTypeName_IsRefusedIn(string position, string source, string expectedMessage)
    {
        var thrown = Record.Exception(() => TrulicParser.Parse(source));
        Assert.True(thrown is not null,
            $"A built-in type name was accepted as {position}. If the language now allows it, "
            + "the intrinsic guard in ExpressionEmitter can meet such a head at emit and must be "
            + "re-measured against #634.");
        Assert.True(thrown!.Message.Contains(expectedMessage, StringComparison.Ordinal),
            $"The refusal of a built-in type name as {position} changed message; "
            + $"expected it to contain \"{expectedMessage}\", got: {thrown.Message}");
    }

    /// <summary>
    /// The one position a built-in type name IS accepted in — an import alias
    /// spelled <c>Bytes</c> — never reaches emit with that head: the rewriter
    /// qualifies the call into the imported module's functions class first, so
    /// the propagation fires and the program compiles. Executed, because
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
    /// A value spelled with a built-in type name reaches a call target only
    /// through UFCS, and the rewriter lowers that to a BARE call before emit —
    /// so it never presents as <c>Bytes.Risky</c> either.
    /// </summary>
    [Fact]
    public void AParameterNamedLikeABuiltInType_KeepsItsPropagation()
    {
        var modules = new[] { $$"""
            module Hd.App2

            {{RejectingCallee}}

            /// Adds one to a doubled number.
            pure Bump(Bytes: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
              }
            {
              let safe = Bytes.Risky();
              return safe + 1;
            }
            """ }.Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["App2.trulic"], "a UFCS call on a parameter named `Bytes`");

        var bump = Function(assembly, "Hd.App2", "App2Functions", "Bump");
        var rejected = bump.Invoke(null, [-1L])!;
        Assert.True((bool)Member(rejected, "IsError"));
        Assert.Equal(7L, Member(bump.Invoke(null, [3L])!, "Value"));
    }

    [Fact(Skip = "Requires #704: a BARE call reads the project-wide rejection map")]
    public void ALocalTotalCallee_IsNotWrappedByAForeignNamesakesRejection()
    {
        // Stays bare through the rewriter (a same-module callee in a function
        // body), so it reads the project-wide map and takes the foreign
        // namesake's rejects: CS1061 on `long`, at efb9a91 and today.
        var modules = new[] { ForeignRejectingNamesake, """
            module Cl.App2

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

            /// Adds one to a doubled number.
            pure Bump(n: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
              }
            {
              let safe = Risky(n);
              return safe + 1;
            }
            """ }.Select(TrulicParser.Parse).ToList();
        var assembly = Load(modules, ["Foreign.trulic", "App2.trulic"],
            "local total callee under a foreign rejecting namesake");

        var bump = Function(assembly, "Cl.App2", "App2Functions", "Bump");
        var accepted = bump.Invoke(null, [-3L])!;
        Assert.True((bool)Member(accepted, "IsOk"));
        Assert.Equal(-5L, Member(accepted, "Value"));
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
        var (modules, paths) = Program(rejects: true, "imported-path-qualified", "function-body");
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
        var (modules, paths) = Program(rejects: true, "imported-path-qualified", "projection-handler");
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
        Assert.Equal(6L, Member(Member(accepted, "Value"), "Total"));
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
        var (modules, paths) = Program(rejects: false, "imported-path-qualified", "function-body");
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
        // The claim is "a program `compile check` accepts", so pin the premise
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
