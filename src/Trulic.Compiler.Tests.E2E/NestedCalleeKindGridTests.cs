using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The emits inference decides a function's <b>emitted signature</b> and the
/// intent its manifest and facade advertise. It answers that by walking the
/// body for call targets, and a walk that falls off its end for a node kind
/// leaves a caller whose emitting callee is nested in that kind UNWRAPPED.
/// <para>
/// The instrument is the emitted signature, not <c>emit → Roslyn</c>: a caller
/// that genuinely inherits an emit edge does not compile at all today, in EVERY
/// shape including the plainest (<c>return Log(n);</c> emits
/// <c>bool __Inner() { return Log(n); }</c> over a <c>DomainOutcome&lt;bool&gt;</c>
/// callee → CS0029). That is pre-existing and orthogonal — the call site never
/// unwraps the callee's outcome — so Roslyn cleanliness cannot separate "edge
/// found" from "edge missed" here, while the signature separates them exactly.
/// The <c>SomeExpr</c> cell is the proof that a diagnostic is not available
/// either: it compiles clean in BOTH states and differs only in its contract.
/// </para>
/// <para>
/// The axis is DERIVED from <c>AstWalk.Children</c>'s own IL, so
/// a node kind added to the shared traversal fails this gate until it is
/// crossed here or given a stated reason.
/// </para>
/// </summary>
public class NestedCalleeKindGridTests
{
    /// <param name="Body">`Caller`'s body.</param>
    /// <param name="Expected">The emitted signature `Caller` must carry.</param>
    private sealed record Cell(string Body, string V1, string V0, string Expected)
    {
        /// <summary>`Caller`'s parameter list — varied only where the cell's
        /// construct needs a different input shape (the lambda cell maps a
        /// list).</summary>
        public string Param { get; init; } = "n: Integer";

        /// <summary>`Caller`'s declared return type.</summary>
        public string Ret { get; init; } = "Boolean";

        /// <summary>The two rows' inputs, which must fill `Caller`'s
        /// parameter: a whole number for `n: Integer`, a list for the lambda
        /// cell's `xs: List&lt;Integer&gt;` (a scalar at a list parameter is
        /// TRULIC2115, #1035).</summary>
        public string In1 { get; init; } = "1";

        public string In0 { get; init; } = "0";

        /// <summary>
        /// The error codes analysis reports for the cell. Empty for a program
        /// the pipeline emits; <c>TRULIC2139</c> where the emitting call sits
        /// in a position the statement evaluates only on some paths (#694):
        /// the call-site lowering hoists an emitting call ahead of its
        /// statement, which it cannot do for a call the program may not run,
        /// so the refusal rule declines the cell. The inference still walks
        /// the kind — the signature assertion holds either way — and a
        /// refused cell pins that the two agree about WHICH call it is.
        /// </summary>
        public string[] Errors { get; init; } = [];
    }

    private static readonly string[] Conditional = ["TRULIC2139"];

    private const string Wrapped = "public static global::Trulic.Runtime.DomainOutcome<bool> Caller(long n)";
    private const string Plain = "public static bool Caller(long n)";
    private const string WrappedList =
        "public static global::Trulic.Runtime.DomainOutcome<global::Trulic.Runtime.TrulicList<bool>> Caller(this global::Trulic.Runtime.TrulicList<long> xs)";

    private static readonly Dictionary<string, Cell> Cells = new(StringComparer.Ordinal)
    {
        // --- controls: kinds the walk already descended into ------------------
        ["CallExpr — return Log(n)"] =
            new("return LogB(n);", "true", "false", Wrapped),
        ["LetStatement — let b = Log(n)"] =
            new("let b = LogB(n);\n  return b;", "true", "false", Wrapped),
        ["IfStatement — if (Log(n))"] =
            new("if (LogB(n)) { return true; }\n  return false;", "true", "false", Wrapped),
        ["BinaryExpr — Log(n) == true"] =
            new("return LogB(n) == true;", "true", "false", Wrapped),
        ["MatchExpr — arm body"] =
            new("return match n > 0 {\n    true => LogB(n)\n    false => false\n  };", "true", "false", Wrapped)
            { Errors = Conditional },
        ["MemberAccessExpr — UFCS n.Log()"] =
            new("return n.LogB();", "true", "false", Wrapped),
        // `xs.map(x => …)` is the surface syntax — `Parser.ParseCallArg` is the
        // only place a LambdaExpr is constructed, and it is reachable from an
        // ordinary function body. An earlier draft of this grid excused the kind
        // with "no surface syntax reaches a lambda body", which was FALSE; a
        // reason is a claim, and this one was refuted by asking the parser.
        ["LambdaExpr — lambda body"] =
            new("return xs.map(x => LogB(x));", "[true]", "[false]", WrappedList)
            { Param = "xs: List<Integer>", Ret = "List<Boolean>", In1 = "[1]", In0 = "[0]", Errors = Conditional },
        ["ConstructExpr — shape field value"] =
            new("let b = Box { Size: LogI(n) };\n  return b.Size > 0;", "true", "false", Wrapped),
        ["WithExpr — with-update value"] =
            new("let b = Box { Size: 1 };\n  let c = b with { Size: LogI(n) };\n  return c.Size > 0;", "true", "false", Wrapped),
        ["IndexedFieldAssignment — indexed with-update value"] =
            new("let b = Bag { Xs: [1, 2] };\n  let c = b with { Xs[0]: LogI(n) };\n  return c.Xs[0] > 0;", "true", "false", Wrapped),
        ["no call at all (silence)"] =
            new("return n > 0;", "true", "false", Plain),

        // --- the seven the hand-rolled switch fell off ------------------------
        ["UnaryExpr — !Log(n)"] =
            new("return !LogB(n);", "false", "true", Wrapped),
        ["IfExpr — branch of an if EXPRESSION"] =
            new("return if (n > 0) { LogB(n) } else { false };", "true", "false", Wrapped)
            { Errors = Conditional },
        ["IndexExpr — index operand"] =
            new("return [false, true][LogI(n)];", "true", "false", Wrapped),
        ["ListExpr — list element"] =
            new("let xs = [LogB(n)];\n  return xs[0];", "true", "false", Wrapped),
        ["SomeExpr — Some(Log(n))"] =
            new("let o = Some(LogB(n));\n  return n > 0;", "true", "false", Wrapped),
        ["RoundedExpr — rounded operand"] =
            new("return (LogD(n) / 2.00 rounded HalfUp to 2) > 0.00;", "true", "true", Wrapped),
        ["TableExpr — row result"] =
            new("return table (n) {\n    (> 0) => LogB(n)\n    (_) => false\n  };", "true", "false", Wrapped)
            { Errors = Conditional },

        // --- the DIRECT-emit walk, which had the same shape -------------------
        // `CollectEmitRefs` was a second hand-rolled switch in the same class,
        // with cases for Block / IfStatement / MatchExpr only. Unlike the call
        // walk it turned out to have NO live witness, and that was measured
        // rather than assumed: `emit` is a STATEMENT, statements nest only under
        // a block, an if-statement branch, or a match-arm body, and a
        // statement-shaped `match` cannot sit in an expression position at all
        // (`let b = match … { true => { emit …; return true; } … }` is rejected
        // TRULIC2050 ×2). So this cell crosses the axis and is INERT against
        // restoring the old switch — stated, not claimed as a pin. The walk was
        // rewritten anyway: the next statement-bearing construct inherits it
        // instead of needing a case.
        ["EmitStatement — emit under a statement-shaped match"] =
            new("match n > 0 {\n    true => {\n      emit Ev.Happened;\n      return true;\n    }\n    false => { return false; }\n  };",
                "true", "false", Wrapped),
    };

    private static string Source(Cell cell) => $$"""
        module App

        union Ev {
          Happened
        }

        shape Box {
          Size: Integer
        }

        shape Bag {
          Xs: List<Integer>
        }

        pure LogB(n: Integer): Boolean
          verify "b" {
            (1) == true
            (0) == false
          }
        {
          emit Ev.Happened;
          return n > 0;
        }

        pure LogI(n: Integer): Integer
          verify "i" {
            (1) == 1
            (0) == 0
          }
        {
          emit Ev.Happened;
          return n;
        }

        pure LogD(n: Integer): Decimal
          verify "d" {
            (1) == 4.00
            (0) == 4.00
          }
        {
          emit Ev.Happened;
          return 4.00;
        }

        pure Caller({{cell.Param}}): {{cell.Ret}}
          verify "c" {
            ({{cell.In1}}) == {{cell.V1}}
            ({{cell.In0}}) == {{cell.V0}}
          }
        {
          {{cell.Body}}
        }
        """;

    public static TheoryData<string> CellNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cells.Keys.OrderBy(k => k, StringComparer.Ordinal)) data.Add(name);
        return data;
    }

    /// <summary>
    /// Every cell's fixture is a program the pipeline would actually emit — a
    /// parse-only fixture would make the signature assertion a claim about
    /// something analysis rejects — or one whose only refusal is the
    /// conditional-position rule the cell states (<see cref="Cell.Errors"/>).
    /// </summary>
    [Theory]
    [MemberData(nameof(CellNames))]
    public void EveryCell_IsAnalysisClean(string name)
    {
        var errors = Compiler.Analysis.SemanticAnalyzer
            .Analyze([TrulicParser.Parse(Source(Cells[name]))])
            .Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(Cells[name].Errors, errors);
    }

    [Theory]
    [MemberData(nameof(CellNames))]
    public void ANestedEmittingCallee_WrapsTheEnclosingSignature(string name)
    {
        var cell = Cells[name];
        Assert.Equal(cell.Expected, SignatureOfCaller(Source(cell)));
    }

    /// <summary>
    /// The over-fire twin, and the reason the walk rides
    /// <c>AstWalk.EvaluatedChildren</c> rather than
    /// <c>Children</c>: a bare variant pattern `Ready(v) =&gt;` parses as a
    /// <see cref="CallExpr"/> over `Ready`, textually identical to a call. A
    /// walk that descends into pattern positions reports an edge to the
    /// same-named emitting FUNCTION and wraps a function that emits nothing.
    /// Measured: with <c>Children</c>, `Classify` emits
    /// <c>DomainOutcome&lt;long&gt;</c>; the program compiles clean either way,
    /// so the signature is again the only instrument.
    /// </summary>
    [Fact]
    public void AVariantPatternIsNotACall()
    {
        const string source = """
            module App

            union Ev {
              Happened
            }

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Boolean
              verify "r" {
                (1) == true
                (0) == false
              }
            {
              emit Ev.Happened;
              return n > 0;
            }

            pure Classify(s: Status): Integer
              verify "c" {
                (Status.Idle) == 0
              }
            {
              return match s {
                Idle => 0
                Ready(v) => v
              };
            }
            """;

        var errors = Compiler.Analysis.SemanticAnalyzer
            .Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .ToList();
        Assert.Equal(Array.Empty<string>(), errors);

        Assert.Equal(
            "public static long Classify(this Status s)",
            SignatureOf(source, " Classify("));
    }

    /// <summary>
    /// The anti-vacuity twin for the cell above: the SAME shape with the
    /// destructured payload actually flowing into a call must still take the
    /// edge, so "patterns are excluded" cannot degrade into "match arms are
    /// excluded".
    /// </summary>
    [Fact]
    public void APayloadBindingPassedToAnEmittingCallee_StillTakesTheEdge()
    {
        const string source = """
            module App

            union Ev {
              Happened
            }

            union Status {
              Idle
              Ready(N: Integer)
            }

            pure Ready(n: Integer): Integer
              verify "r" {
                (1) == 1
                (0) == 0
              }
            {
              emit Ev.Happened;
              return n;
            }

            pure Classify(s: Status): Integer
              verify "c" {
                (Status.Idle) == 0
              }
            {
              return match s {
                Idle => 0
                Ready(v) => Ready(v)
              };
            }
            """;

        Assert.Equal(
            "public static global::Trulic.Runtime.DomainOutcome<long> Classify(this Status s)",
            SignatureOf(source, " Classify("));
    }

    // ---- the derived axis ----------------------------------------------------

    /// <summary>
    /// Node kinds the shared traversal descends into that this grid does not
    /// cross, each with the reason.
    /// <para>
    /// <b>A reason is a CLAIM, and four of this list's first draft were false.</b>
    /// `LambdaExpr` was excused with "no surface syntax reaches a lambda body" —
    /// refuted by `Parser.ParseCallArg`. `WithExpr`, `IndexedFieldAssignment`
    /// and `ConstructExpr` were excused as "reachable only from a transition
    /// arrow" — refuted by writing them in a function body, where all four now
    /// hold real cells that pass. An unmeasured claim in a gate is worse than an
    /// absent one, because it reads as considered. Every entry left here was
    /// measured, not reasoned.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotCrossed =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Structural: EVERY cell's body is a Block whose statements are
            // ExprStatement / ReturnStatement, so all three are crossed by all
            // twenty cells rather than by one of their own.
            ["Block"] = "every cell's body is one",
            ["ExprStatement"] = "every statement-shaped cell lowers through one",
            ["ReturnStatement"] = "every cell's body ends in one",

            // Crossed inline: a ConstructExpr's and a WithExpr's assignment
            // entries ARE FieldAssignments, so the three cells above reach this
            // node on the way to the call they nest.
            ["FieldAssignment"] = "reached inline by the ConstructExpr / WithExpr / IndexedFieldAssignment cells — their assignment entries are FieldAssignments",

            // A call nested in a `reject` argument cannot move the signature:
            // the rejecting shape is decided by `rejects`, so the cell would
            // pass in both states and assert nothing.
            ["RejectStatement"] = "the rejecting signature is decided by `rejects`, not by a nested edge",

            // A pattern holds no call: its case is a name or a payload of
            // names and literals, and the name it binds is a leaf (#1241, D16).
            ["BindingPattern"] = "a pattern holds no call; its case and the name it binds are leaves",
        };

    /// <summary>
    /// Every child-bearing node kind <c>AstWalk.Children</c>
    /// dispatches is a grid cell or carries a stated reason. Read from the
    /// walk's IL, so a kind added there fails here rather than joining a
    /// hand-written list nobody extends.
    /// <para>
    /// <b>What this cannot see</b>: it is derived from the TRAVERSAL, so a node
    /// kind that is missing from <c>AstWalk.Children</c> itself is invisible to
    /// it — that axis belongs to <c>BindingWalkConvergenceTests</c>, which
    /// derives from the AST catalog instead. The two gates are stacked
    /// deliberately: this one says "the traversal is crossed", that one says
    /// "the traversal is complete".
    /// </para>
    /// </summary>
    [Fact]
    public void EveryKindTheSharedWalkDescendsInto_IsCrossedOrReasoned()
    {
        // `AstWalk` is internal to the compiler and this assembly is not a
        // friend, so the traversal is resolved by name from the compiler's
        // metadata. Reading IL needs no accessibility; a rename fails loudly
        // here rather than shrinking the derived set to nothing.
        var astWalk = typeof(TrulicParser).Assembly.GetType("Trulic.Compiler.Analysis.AstWalk")
            ?? throw new InvalidOperationException(
                "Trulic.Compiler.Analysis.AstWalk not found — the derived axis has no subject.");

        var dispatched = IlProbe.DispatchedAstTypes(IlProbe.IteratorMoveNext(astWalk, "Children"))
            .Where(IlProbe.HasAstNodeChild)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        // Non-vacuity: an IL read that stops seeing the switch would make the
        // difference empty and pass this silently.
        Assert.Contains("TableExpr", dispatched);
        Assert.Contains("MatchExpr", dispatched);
        Assert.Equal(24, dispatched.Count);

        var crossed = Cells.Keys
            .Select(name => name.Split(' ')[0])
            .ToHashSet(StringComparer.Ordinal);

        var unaccounted = dispatched
            .Where(k => !crossed.Contains(k) && !NotCrossed.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AstWalk.Children descends into node kind(s) this grid neither crosses nor gives a "
            + "reason for — an emitting callee nested in one would leave the enclosing signature "
            + "unwrapped with nothing to notice: " + string.Join(", ", unaccounted));

        // And no reason names a kind the walk does not descend into, so a stale
        // entry cannot mask a regression.
        var stale = NotCrossed.Keys.Where(k => !dispatched.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "Stale NotCrossed entries: " + string.Join(", ", stale));
    }

    // ---- helpers -------------------------------------------------------------

    private static string SignatureOfCaller(string source) => SignatureOf(source, " Caller(");

    private static string SignatureOf(string source, string needle) =>
        Compiler.CodeGen.CodeGenPipeline
            .EmitProject([TrulicParser.Parse(source)], ["App.trulic"], config: null)
            .SelectMany(e => e.SourceText.Split('\n'))
            .Where(l => l.Contains(needle, StringComparison.Ordinal)
                        && l.Contains("static", StringComparison.Ordinal))
            .Select(l => l.Trim())
            .FirstOrDefault() ?? "<no signature emitted>";
}
