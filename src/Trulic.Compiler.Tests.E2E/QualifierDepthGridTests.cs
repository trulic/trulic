using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round 23 fixed "a dotted target may be a construction, not a call" and varied
/// the CONSTRUCT KIND while holding QUALIFIER DEPTH fixed at one. `Lib.Status.Ready(n)`
/// and `L.Status.Ready(n)` are legal spellings of the same construction, and both
/// were classified as calls (#602 review round 24).
/// <para>
/// So depth is a grid dimension, crossed against the two spellings that share the
/// syntax — a construction, which must yield no emit edge, and a genuine qualified
/// call, which must keep one. The instrument is the property that needs no oracle
/// for "is this a call": <b>an emitting function that is out of scope, or a
/// construction that calls nothing, must never change the caller's emitted
/// signature</b>. Every cell also emit-compiles, which is what pins the MANIFEST:
/// the manifest's unwrap, the facade's signature and the function's own signature
/// all read the same inference, so a disagreement between them is a Roslyn error
/// rather than something a string match has to notice.
/// </para>
/// <para>
/// The sub-cube: depth × spelling, with the import-filter axis crossed separately
/// below rather than fully — `import Lib { … }` and the alias forms multiply, and
/// the cells that would be added are the same two spellings again. What is NOT
/// covered is depth ≥ 3 through a multi-segment module path combined with an
/// explicit alias, because an alias replaces the whole path and cannot then be
/// prefixed.
/// </para>
/// </summary>
public class QualifierDepthGridTests
{
    private const string LibStatus = """
        module Lib.Util

        union Status {
          Idle
          Ready(N: Integer)
        }

        pure Ready(n: Integer): Boolean
          verify "ready" {
            (1) == true
            (0) == false
          }
        {
          return n > 0;
        }
        """;

    /// <summary>The unrelated module whose emitting `Ready` must never leak.</summary>
    private static string Far(string name) => $$"""
        module Unrelated.Lib

        union Ev {
          Happened
        }

        pure {{name}}(n: Integer): Boolean
          verify "far" {
            (1) == true
            (0) == false
          }
        {
          emit Ev.Happened;
          return n > 0;
        }
        """;

    public static TheoryData<string> Depths()
    {
        var data = new TheoryData<string>();
        foreach (var name in Spellings.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    /// <param name="Import">The import clause the consumer writes.</param>
    /// <param name="Expr">The `X.Y(args)` expression under test.</param>
    /// <param name="Returns">The consumer function's declared return type.</param>
    private sealed record Spelling(string Import, string Expr, string Returns, string Verify);

    private static readonly Dictionary<string, Spelling> Spellings = new(StringComparer.Ordinal)
    {
        // --- the CONSTRUCTION spelling, at every qualifier depth ---------------
        ["ctor depth 1 — Status.Ready(n)"] =
            new("import Lib.Util { Status }", "Status.Ready(n)", "Status", "(1) is Status.Ready"),
        ["ctor depth 2 — Util.Status.Ready(n)"] =
            new("import Lib.Util { Status }", "Util.Status.Ready(n)", "Status", "(1) is Status.Ready"),
        ["ctor depth 3 — Lib.Util.Status.Ready(n)"] =
            new("import Lib.Util { Status }", "Lib.Util.Status.Ready(n)", "Status", "(1) is Status.Ready"),
        ["ctor alias — L.Status.Ready(n)"] =
            new("import Lib.Util as L { Status }", "L.Status.Ready(n)", "Status", "(1) is Status.Ready"),

        // --- the CALL spelling, at every qualifier depth -----------------------
        // These must KEEP their edge, which is what stops the fix from being
        // "decline every dotted target".
        ["call depth 2 — Util.Ready(n)"] =
            new("import Lib.Util { Ready }", "Util.Ready(n)", "Boolean", "(1) == true"),
        ["call depth 3 — Lib.Util.Ready(n)"] =
            new("import Lib.Util { Ready }", "Lib.Util.Ready(n)", "Boolean", "(1) == true"),
        ["call alias — L.Ready(n)"] =
            new("import Lib.Util as L { Ready }", "L.Ready(n)", "Boolean", "(1) == true"),
    };

    private static string App(Spelling s) => $$"""
        module App

        {{s.Import}}

        pure Make(n: Integer): {{s.Returns}}
          verify "make" {
            {{s.Verify}}
          }
        {
          return {{s.Expr}};
        }
        """;

    /// <summary>
    /// The differential: an emitting `Ready` in a module `App` does not import
    /// must not change `Make`'s emitted signature, at any qualifier depth and in
    /// either spelling.
    /// </summary>
    [Theory]
    [MemberData(nameof(Depths))]
    public void AnOutOfScopeEmitter_NeverChangesTheSignature(string spelling)
    {
        var app = App(Spellings[spelling]);

        var collided = SignatureOf(app, Far("Ready"));
        var control = SignatureOf(app, Far("Elsewhere"));

        Assert.Equal(control, collided);
    }

    /// <summary>
    /// Every cell emit-compiles, or is classified against the issue that says
    /// why not. This is the MANIFEST check: a wrong inference makes the
    /// function's signature and the manifest's unwrap disagree, and Roslyn
    /// reports that rather than leaving it to a string match.
    /// <para>
    /// Clean is the default and the exception is asserted in both directions,
    /// so #650 being fixed fails here rather than passing silently.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(Depths))]
    public void EveryCell_EmitsAndCompiles(string spelling)
    {
        var outcome = InvariantClassifier.ClassifySources(
        [
            ("App.trulic", App(Spellings[spelling])),
            ("Lib.trulic", LibStatus),
            ("Far.trulic", Far("Ready")),
        ]);

        var expected = KnownBroken.TryGetValue(spelling, out var known) ? known : "clean";
        Assert.Equal(expected, outcome.Render());
    }

    /// <summary>
    /// Cells that do not emit-compile, each against the issue that explains it.
    /// Pre-existing and unrelated to this round's fix: the differential above
    /// passes for every cell here.
    /// </summary>
    private static readonly Dictionary<string, string> KnownBroken = new(StringComparer.Ordinal)
    {
        // #650 — a dotted module-path-qualified CALL emits an unresolvable C#
        // name. The construction at the same depth is clean, which is what
        // separates this from anything round 24 touched.
        ["call depth 3 — Lib.Util.Ready(n)"] = "invariant-violation [CS0234]",
    };

    /// <summary>
    /// The anti-vacuity twin for the whole grid: the CONSTRUCTION cells must not
    /// be passing merely because nothing is inferred any more. A visible
    /// emitting callee still has to propagate — otherwise the emitted body would
    /// return a wrapper from an unwrapped signature.
    /// </summary>
    [Fact]
    public void AVisibleEmittingCallee_StillPropagates()
    {
        var app = """
            module App

            import Lib.Emitting { Log }

            pure Caller(n: Integer): Boolean
            {
              return Log(n);
            }
            """;
        var lib = """
            module Lib.Emitting

            union Ev {
              Happened
            }

            pure Log(n: Integer): Boolean
            {
              emit Ev.Happened;
              return n > 0;
            }
            """;

        var signature = Trulic.Compiler.CodeGen.CodeGenPipeline
            .EmitProject([TrulicParser.Parse(app), TrulicParser.Parse(lib)],
                ["App.trulic", "Lib.trulic"], config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .First(l => l.Contains(" Caller(", StringComparison.Ordinal)
                        && l.Contains("static", StringComparison.Ordinal));

        Assert.Contains("DomainOutcome<bool>", signature, StringComparison.Ordinal);
    }

    /// <summary>
    /// The import-filter axis: a declaration the import's TYPE LIST excludes is
    /// out of scope, so it cannot contribute an emit edge even though its module
    /// is imported. Round 23's narrowing reduced visibility to module NAMES and
    /// admitted every function in the module (#602 review round 24).
    /// </summary>
    [Fact]
    public void ATypeListExcludedFunction_ContributesNoEdge()
    {
        var lib = """
            module Lib.Mixed

            union Status {
              Idle
              Ready(N: Integer)
            }

            union Ev {
              Happened
            }

            pure Emitting(n: Integer): Boolean
            {
              emit Ev.Happened;
              return n > 0;
            }
            """;
        // Only `Status` is imported. `Emitting` is out of scope, so the LOCAL
        // `Emitting` is what `Caller` names.
        var app = """
            module App

            import Lib.Mixed { Status }

            pure Emitting(n: Integer): Boolean
            {
              return n > 0;
            }

            pure Caller(n: Integer): Boolean
            {
              return Emitting(n);
            }
            """;

        var signature = Trulic.Compiler.CodeGen.CodeGenPipeline
            .EmitProject([TrulicParser.Parse(app), TrulicParser.Parse(lib)],
                ["App.trulic", "Lib.trulic"], config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .First(l => l.Contains(" Caller(", StringComparison.Ordinal)
                        && l.Contains("static", StringComparison.Ordinal));

        Assert.DoesNotContain("DomainOutcome", signature, StringComparison.Ordinal);
    }

    private static string SignatureOf(string app, string far) =>
        Trulic.Compiler.CodeGen.CodeGenPipeline
            .EmitProject(
                [TrulicParser.Parse(app), TrulicParser.Parse(LibStatus), TrulicParser.Parse(far)],
                ["App.trulic", "Lib.trulic", "Far.trulic"], config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .First(l => l.Contains(" Make(", StringComparison.Ordinal)
                        && l.Contains("static", StringComparison.Ordinal))
            .Trim();
}
