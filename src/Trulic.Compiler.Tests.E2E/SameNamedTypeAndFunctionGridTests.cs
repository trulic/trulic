using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A declared type may share its name with a function or a transition entry
/// of its module (language reference §3.5.1). The grid crosses what stands
/// beside the type (<c>pure X</c>, or a transition entry <c>X</c> of another
/// union) with each declared-type kind and each use of the type. A legal cell
/// analyses clean, compiles and runs every row Verified, and its generated
/// claims are the control's, refused or Verified alike; a refused cell has
/// the exact Trulic errors it lists. A cell has the same diagnostics as the
/// module without the pair (the function left out, or the entry named
/// <c>Z</c>), except where the shared name is itself the refusal: an entry
/// named after a union is that union's fact group (TRULIC2003).
/// </summary>
public sealed class SameNamedTypeAndFunctionGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-same-named-" + Guid.NewGuid().ToString("N"));

    public SameNamedTypeAndFunctionGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The function beside the type. It does not return its input, so
    /// a cell whose call names the function shows it in its rows.</summary>
    private const string Function = """
        pure X(a: Integer): Integer
          verify "fn" {
            (1) == 101
          }
        {
          return a + 100;
        }
        """;

    private static readonly string[] Kinds = ["alias", "shape", "entity", "union", "error", "enum"];

    private static readonly string[] UseNames = ["member", "construction", "rejection", "match"];

    private static readonly string[] Besides = ["function", "entry"];

    /// <summary>The declaration of each kind, named <c>X</c>. A shape or an
    /// entity carries its check only where a row can reach it.</summary>
    private static string Declaration(string kind, bool checkedRecord) => kind switch
    {
        "alias" => """
            type X: Integer
              check value > 0 rejects NonPositive("a count is positive")
            """,
        "shape" or "entity" => $$"""
            {{kind}} X {
            {{(kind == "entity" ? "  Id: Integer\n" : "")}}  N: Integer
            {{(checkedRecord ? "  check N >= 0 rejects Negative(\"a count is never negative\")\n" : "")}}
              example One {
            {{(kind == "entity" ? "    Id: 1\n" : "")}}    N: 1
              }
            }

            shape Y {
              M: Integer
            }

            union Held(X, Y)
            """,
        "union" => """
            union X {
              A
              B(N: Integer)
            }
            """,
        "error" => """
            error X {
              Spare
              Bad(N: Integer)
            }
            """,
        "enum" => """
            enum X {
              Lo
              Hi
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>A function that rejects with the type's check, so the
    /// check's false side has its row.</summary>
    private static string Make(string kind) => kind == "alias"
        ? """
            pure Make(a: Integer): Integer
              rejects X.NonPositive
              verify "make" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              let v: X = a;
              return v;
            }
            """
        : $$"""
            pure Make(a: Integer): Integer
              rejects X.Negative
              verify "make" {
                (1) == 1
                (-1) rejects X.Negative
              }
            {
              let s = {{(kind == "entity" ? "X { Id: 1, N: a }" : "X { N: a }")}};
              return s.N;
            }
            """;

    // ---- beside a function: the use is a function body --------------------

    /// <summary>
    /// The uses beside <c>pure X</c>, by kind. <c>member</c> reads a member
    /// through the type's name (a case, an example; an alias has no member a
    /// body reads, so its cell lands a value in it); <c>construction</c>
    /// builds a value (an alias's call form <c>X(a)</c> names the function,
    /// §3.5.1); <c>rejection</c> rejects with the type, in a check and a
    /// <c>reject</c>; <c>match</c> names it in a pattern. A null refusal is a
    /// legal cell.
    /// </summary>
    private static readonly Dictionary<(string Kind, string Use), (string Source, string[]? Refused)> FunctionUses = new()
    {
        [("alias", "member")] = ("""
            pure Use(a: Integer): Integer
              rejects X.NonPositive
              verify "use" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              let v: X = a;
              return v;
            }
            """, null),
        // `X(a)` is the call of `pure X` (101 for 1), and its result lands in
        // the alias (0 for -100 is refused).
        [("alias", "construction")] = ("""
            pure Use(a: Integer): Integer
              rejects X.NonPositive
              verify "use" {
                (1) == 101
                (-100) rejects X.NonPositive
              }
            {
              let v: X = X(a);
              return v;
            }
            """, null),
        [("alias", "rejection")] = ("""
            pure Use(a: Integer): Integer
              rejects X.NonPositive
              check a > 0 rejects X.NonPositive
              verify "use" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              return a;
            }
            """, null),
        [("alias", "match")] = ("""
            pure Risky(a: Integer): Integer
              rejects X.NonPositive
              check a > 0 rejects X.NonPositive
              verify "risky" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              return a;
            }

            pure Use(a: Integer): Integer
              verify "use" {
                (1) == 1
                (0) == -1
              }
            {
              return match Risky(a) {
                X.NonPositive => -1
                v => v
              };
            }
            """, null),
        [("shape", "member")] = (RecordMember, null),
        [("shape", "construction")] = (RecordConstruction("X { N: a }"), null),
        [("shape", "rejection")] = (RecordRejection, null),
        [("shape", "match")] = (RecordMatch("X { N: 2 }"), null),
        [("entity", "member")] = (RecordMember, null),
        [("entity", "construction")] = (RecordConstruction("X { Id: 1, N: a }"), null),
        [("entity", "rejection")] = (RecordRejection, null),
        [("entity", "match")] = (RecordMatch("X { Id: 1, N: 2 }"), null),
        [("union", "member")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
              }
            {
              let x: X = X.A;
              return x == X.A;
            }
            """, null),
        [("union", "construction")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
                (2) == false
              }
            {
              let x: X = X.B(a);
              return x == X.B(1);
            }
            """, null),
        // A union is no error declaration, so nothing rejects with it.
        [("union", "rejection")] = ("""
            pure Use(a: Integer): Integer
              rejects X
              check a != 5 rejects X.A
              verify "use" {
                (1) == 1
                (5) rejects X.A
              }
            {
              return a;
            }
            """, [DiagnosticCodes.TypeMismatch]),
        [("union", "match")] = ("""
            pure Use(a: Integer): Integer
              verify "use" {
                (0) == 0
                (3) == 3
              }
            {
              let x: X = if (a == 0) { X.A } else { X.B(a) };
              return match x {
                X.A => 0
                X.B(n) => n
              };
            }
            """, null),
        [("error", "member")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
              }
            {
              let e: X = X.Spare;
              return e == X.Spare;
            }
            """, null),
        [("error", "construction")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
                (2) == false
              }
            {
              let e: X = X.Bad(a);
              return e == X.Bad(1);
            }
            """, null),
        [("error", "rejection")] = ("""
            pure Use(a: Integer): Integer
              rejects X
              check a != 5 rejects X.Spare
              verify "use" {
                (1) == 1
                (5) rejects X.Spare
                (6) rejects X.Bad
              }
            {
              if (a == 6) {
                reject X.Bad(a);
              }
              return a;
            }
            """, null),
        [("error", "match")] = ("""
            pure Risky(a: Integer): Integer
              rejects X
              check a != 5 rejects X.Spare
              verify "risky" {
                (1) == 1
                (5) rejects X.Spare
                (6) rejects X.Bad
              }
            {
              if (a == 6) {
                reject X.Bad(a);
              }
              return a;
            }

            pure Use(a: Integer): Integer
              verify "use" {
                (1) == 1
                (5) == 0
                (6) == 60
              }
            {
              return match Risky(a) {
                X.Spare => 0
                X.Bad(n) => n * 10
                v => v
              };
            }
            """, null),
        [("enum", "member")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
              }
            {
              let k: X = X.Lo;
              return k == X.Lo;
            }
            """, null),
        // An enum member is a constant, never built (§3.5.2).
        [("enum", "construction")] = ("""
            pure Use(a: Integer): Boolean
              verify "use" {
                (1) == true
              }
            {
              let k: X = X.Lo();
              return k == X.Lo;
            }
            """, [DiagnosticCodes.EnumMemberApplied]),
        [("enum", "rejection")] = ("""
            pure Use(a: Integer): Integer
              rejects X
              check a != 5 rejects X.Lo
              verify "use" {
                (1) == 1
                (5) rejects X.Lo
              }
            {
              return a;
            }
            """, [DiagnosticCodes.TypeMismatch]),
        [("enum", "match")] = ("""
            pure Use(a: Integer): Integer
              verify "use" {
                (0) == 1
                (3) == 2
              }
            {
              let k: X = if (a == 0) { X.Lo } else { X.Hi };
              return match k {
                X.Lo => 1
                X.Hi => 2
              };
            }
            """, null),
    };

    private const string RecordMember = """
        pure Use(a: Integer): Integer
          verify "use" {
            (1) == 1
          }
        {
          return X.One.N;
        }
        """;

    private static string RecordConstruction(string record) => $$"""
        pure Use(a: Integer): Integer
          rejects X.Negative
          verify "use" {
            (1) == 1
            (-1) rejects X.Negative
          }
        {
          let s = {{record}};
          return s.N;
        }
        """;

    private const string RecordRejection = """
        pure Use(a: Integer): Integer
          rejects X.Negative
          check a >= 0 rejects X.Negative
          verify "use" {
            (1) == 1
            (-1) rejects X.Negative
          }
        {
          return a;
        }
        """;

    private static string RecordMatch(string record) => $$"""
        pure Use(h: Held): Integer
          verify "use" {
            ({{record}}) == 2
            (Y { M: 3 }) == 30
          }
        {
          return match h {
            X x => x.N
            Y y => y.M * 10
          };
        }
        """;

    // ---- beside a transition entry: the use is the entry's own code -------

    /// <summary>
    /// The uses beside an entry named <c>X</c> of <c>union Door</c>, written
    /// in the entry: its parameter, its guard and its rejection, which the
    /// block's class emits. Each row calls the entry, so a row that a
    /// same-named function or type claims shows. A transition rejects with an
    /// error declaration only (TRULIC2103), and an entry named after a union
    /// is that union's fact group (TRULIC2003).
    /// </summary>
    private static readonly Dictionary<(string Kind, string Use), (string Param, string Clauses, string Rows, string[]? Refused)> EntryUses = new()
    {
        [("alias", "member")] = ("v: X", "Shut => Open when v > 1", "E(Shut, 2) == Open\nE(Shut, 1) rejects Stuck.Held", null),
        // A call head in the guard names the alias; the entry is no value there.
        [("alias", "construction")] = ("n: Integer", "Shut => Open when X(2) < n", "E(Shut, 3) == Open\nE(Shut, 2) rejects Stuck.Held", null),
        [("alias", "rejection")] = ("n: Integer", "Shut => Open when n < 3\notherwise rejects X.NonPositive", "E(Shut, 1) == Open", [DiagnosticCodes.NonErrorTransitionRejectionType]),
        [("alias", "match")] = ("v: X", "Shut => Open when match v {\n  1 => false\n  _ => true\n}", "E(Shut, 2) == Open\nE(Shut, 1) rejects Stuck.Held", null),
        [("shape", "member")] = ("n: Integer", "Shut => Open when n == X.One.N", "E(Shut, 1) == Open\nE(Shut, 2) rejects Stuck.Held", null),
        [("shape", "construction")] = ("n: Integer", "Shut => Open when X { N: n } == X.One", "E(Shut, 1) == Open\nE(Shut, 2) rejects Stuck.Held", null),
        [("shape", "rejection")] = ("n: Integer", "Shut => Open when n < 3\notherwise rejects X.Negative", "E(Shut, 1) == Open", [DiagnosticCodes.NonErrorTransitionRejectionType]),
        [("shape", "match")] = ("h: Held", "Shut => Open when match h {\n  X x => x.N > 0\n  Y y => y.M < 0\n}", "E(Shut, X { N: 1 }) == Open\nE(Shut, Y { M: 1 }) rejects Stuck.Held", null),
        [("entity", "member")] = ("n: Integer", "Shut => Open when n == X.One.N", "E(Shut, 1) == Open\nE(Shut, 2) rejects Stuck.Held", null),
        // An entity compares by its identity.
        [("entity", "construction")] = ("n: Integer", "Shut => Open when X { Id: n, N: 1 } == X.One", "E(Shut, 1) == Open\nE(Shut, 2) rejects Stuck.Held", null),
        [("entity", "rejection")] = ("n: Integer", "Shut => Open when n < 3\notherwise rejects X.Negative", "E(Shut, 1) == Open", [DiagnosticCodes.NonErrorTransitionRejectionType]),
        [("entity", "match")] = ("h: Held", "Shut => Open when match h {\n  X x => x.N > 0\n  Y y => y.M < 0\n}", "E(Shut, X { Id: 1, N: 1 }) == Open\nE(Shut, Y { M: 1 }) rejects Stuck.Held", null),
        [("union", "member")] = ("k: X", "Shut => Open when k == X.A", "E(Shut, X.A) == Open\nE(Shut, X.B(1)) rejects Stuck.Held", [DiagnosticCodes.DuplicateDeclaration]),
        [("union", "construction")] = ("k: X", "Shut => Open when k == X.B(1)", "E(Shut, X.B(1)) == Open\nE(Shut, X.A) rejects Stuck.Held", [DiagnosticCodes.DuplicateDeclaration]),
        [("union", "rejection")] = ("n: Integer", "Shut => Open\notherwise rejects X.A", "E(Shut, 1) == Open",
            [DiagnosticCodes.DuplicateDeclaration, DiagnosticCodes.NonErrorTransitionRejectionType]),
        [("union", "match")] = ("k: X", "Shut => Open when match k {\n  X.A => true\n  X.B(n) => n > 1\n}", "E(Shut, X.A) == Open\nE(Shut, X.B(0)) rejects Stuck.Held", [DiagnosticCodes.DuplicateDeclaration]),
        [("error", "member")] = ("k: X", "Shut => Open when k == X.Spare", "E(Shut, X.Spare) == Open\nE(Shut, X.Bad(1)) rejects Stuck.Held", null),
        [("error", "construction")] = ("k: X", "Shut => Open when k == X.Bad(1)", "E(Shut, X.Bad(1)) == Open\nE(Shut, X.Spare) rejects Stuck.Held", null),
        [("error", "rejection")] = ("n: Integer", "Shut => Open when n < 3\notherwise rejects X.Spare", "E(Shut, 1) == Open\nE(Shut, 3) rejects X.Spare\nE(Open, 1) rejects NotAllowed", null),
        [("error", "match")] = ("k: X", "Shut => Open when match k {\n  X.Spare => true\n  X.Bad(n) => n > 1\n}", "E(Shut, X.Spare) == Open\nE(Shut, X.Bad(0)) rejects Stuck.Held", null),
        [("enum", "member")] = ("k: X", "Shut => Open when k == X.Lo", "E(Shut, X.Lo) == Open\nE(Shut, X.Hi) rejects Stuck.Held", null),
        [("enum", "construction")] = ("k: X", "Shut => Open when k == X.Lo()", "E(Shut, X.Lo) == Open", [DiagnosticCodes.EnumMemberApplied]),
        [("enum", "rejection")] = ("n: Integer", "Shut => Open\notherwise rejects X.Lo", "E(Shut, 1) == Open",
            [DiagnosticCodes.NonErrorTransitionRejectionType]),
        [("enum", "match")] = ("k: X", "Shut => Open when match k {\n  X.Lo => true\n  X.Hi => false\n}", "E(Shut, X.Lo) == Open\nE(Shut, X.Hi) rejects Stuck.Held", null),
    };

    /// <summary>The holder of the entry, named <paramref name="entry"/>: a
    /// chain its guard leaves open closes on <c>Stuck.Held</c>.</summary>
    private static string Door(string entry, (string Param, string Clauses, string Rows, string[]? Refused) use)
    {
        var clauses = use.Clauses.Contains("otherwise", StringComparison.Ordinal)
            ? use.Clauses
            : use.Clauses + "\notherwise rejects Stuck.Held";
        string Indent(string text, string by) => string.Join("\n", text.Split('\n').Select(line => by + line));
        return $$"""
            error Stuck {
              Held
            }

            union Door {
              Shut
              Open

              transitions {
                init Shut

                {{entry}}({{use.Param}}) {
            {{Indent(clauses, "      ")}}
                }

                verify "door" {
            {{Indent(use.Rows.Replace("E(", entry + "(", StringComparison.Ordinal), "      ")}}
                }
              }
            }
            """;
    }

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var beside in Besides)
        foreach (var kind in Kinds)
        foreach (var use in UseNames)
            data.Add(beside, kind, use);
        return data;
    }

    /// <summary>The module of a cell, with the pair when
    /// <paramref name="paired"/>: beside a function, <c>pure X</c> comes last
    /// so every line before it stays where it is without it; beside an entry,
    /// the entry is named <c>X</c>, or <c>Z</c>, which keeps every column.</summary>
    private static string Module(string beside, string kind, string use, bool paired)
    {
        var parts = new List<string> { "module Test.Cell" };
        if (beside == "function")
        {
            parts.Add(Declaration(kind, checkedRecord: use is "construction" or "rejection"));
            if (use == "rejection" && kind is "shape" or "entity" || kind == "alias" && use is "rejection" or "match")
                parts.Add(Make(kind));
            parts.Add(FunctionUses[(kind, use)].Source);
            if (paired)
                parts.Add(Function);
        }
        else
        {
            parts.Add(Declaration(kind, checkedRecord: false));
            parts.Add(Door(paired ? "X" : "Z", EntryUses[(kind, use)]));
            if (kind == "alias")
                parts.Add(Make(kind));
        }
        return (string.Join("\n\n", parts) + "\n").ReplaceLineEndings("\n");
    }

    internal static void Cell_BesideASameNamedMember_HasItsTrulicOutcome(string root, string beside, string kind, string use)
    {
        var source = Module(beside, kind, use, paired: true);
        var with = Diagnostics(source);
        var without = Diagnostics(Module(beside, kind, use, paired: false))
            .Select(d => d with { Message = d.Message.Replace("'Z'", "'X'", StringComparison.Ordinal) })
            .ToList();

        // The pair changes no diagnostic, except an entry named after a union,
        // which the fact-group rule refuses once, at the entry.
        var added = Difference(with, without);
        Assert.Empty(Difference(without, with));
        if (beside == "entry" && kind == "union")
            Assert.Equal(DiagnosticCodes.DuplicateDeclaration, Assert.Single(added).Code);
        else
            Assert.Empty(added);

        var errors = with.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        if ((beside == "function"
                ? FunctionUses[(kind, use)].Refused
                : EntryUses[(kind, use)].Refused) is { } refused)
        {
            Assert.Equal(refused.Order(StringComparer.Ordinal), errors);
            return;
        }

        Assert.Empty(errors);
        var paired = RunIn(root, "paired", ("Cell.trulic", source));
        AssertRowsVerified(paired, ("Cell.trulic", source));

        // The generated claims are the control's, claim for claim: the same
        // ones refused for the same reason, every other one Verified. The
        // entry's claims carry its name, Z in the control.
        var control = RunIn(root, "control", ("Cell.trulic", Module(beside, kind, use, paired: false)));
        var expected = Claims(control)
            .Select(c => c with { Entry = Renamed(c.Entry) })
            .Select(c => MovedClaims.TryGetValue((beside, kind, use, c.Entry), out var moved) ? c with { Entry = moved } : c)
            .OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
        var actual = Claims(paired);
        Assert.Equal(expected.Select(c => c.Key), actual.Select(c => c.Key));
        Assert.All(actual, c => Assert.True(
            c.State == VerificationState.Verified || c.State == VerificationState.Refused,
            $"{c.Entry}: {c.State} {c.Reason}"));
    }

    /// <summary>The module of the report (#1374): an error and a
    /// function of one name, the function rejecting with it.</summary>
    [Fact]
    public void TheReportedFunctionModule_Runs() => AssertRuns(("Rejection.trulic", """
        module Test.Rejection

        error E {
          Zero
        }

        error F {
          Spare
        }

        pure F(a: Integer): Integer
          rejects E | F
          check a >= 0 rejects E.Zero
          check a != 5 rejects F.Spare
          verify "f" {
            (1) == 1
            (2) == 2
            (-1) rejects E.Zero
            (5) rejects F.Spare
          }
        { return a; }
        """));

    /// <summary>An error and a transition entry of one name, the entry
    /// rejecting with it.</summary>
    [Fact]
    public void TheReportedEntryModule_Runs() => AssertRuns(("Retry.trulic", """
        module Test.Retry

        error Retry {
          GaveUp
        }

        union Status {
          Failed
          Candidate

          transitions {
            init Failed

            Retry(attempts: Integer) {
              Failed => Candidate when attempts < 3
              otherwise rejects Retry.GaveUp
            }

            verify "retries" {
              Retry(Failed, 2) == Candidate
              Retry(Failed, 3) rejects Retry.GaveUp
              Retry(Candidate, 1) rejects NotAllowed
            }
          }
        }
        """));

    /// <summary>A pattern over an imported alias's rejection, in a module
    /// that declares <c>pure X</c>: the owner is spelled from <c>global::</c>.
    /// The import keeps compiling as it did; this pins it under the spelling.</summary>
    [Fact]
    public void AnImportedAliasRejection_BesideAFunction_Runs() => AssertRuns(
        ("Lib.trulic", """
            module Test.Lib

            type X: Integer
              check value > 0 rejects NonPositive("a count is positive")

            pure Risky(a: Integer): Integer
              rejects X.NonPositive
              check a > 0 rejects X.NonPositive
              verify "risky" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              return a;
            }

            pure Make(a: Integer): Integer
              rejects X.NonPositive
              verify "make" {
                (1) == 1
                (0) rejects X.NonPositive
              }
            {
              let v: X = a;
              return v;
            }
            """),
        ("Use.trulic", $$"""
            module Test.Use

            import Test.Lib { X, Risky }

            pure Use(a: Integer): Integer
              verify "use" {
                (1) == 1
                (0) == -1
              }
            {
              return match Risky(a) {
                X.NonPositive => -1
                v => v
              };
            }

            {{Function}}
            """));

    /// <summary>A shape's block over a union of another module gets every
    /// entry of that union, the ones it does not name too: <c>Retry</c> is a
    /// method of <c>JobTransitions</c> only because <c>Phase</c> declares it,
    /// and the shape's clause rejects with the module's <c>error Retry</c>.
    /// The decoration rewrite puts the inherited entry in
    /// the shape's block before emission.</summary>
    [Fact]
    public void AnErrorNamedLikeAGovernedEntry_Runs() => AssertRuns(
        ("Lib.trulic", """
            module Test.Lib

            union Phase {
              Idle
              Busy

              transitions {
                init Idle

                Retry(n: Integer) {
                  Idle => Busy
                }

                Reset(n: Integer) {
                  Busy => Idle
                }

                verify "phase" {
                  Retry(Idle, 1) == Busy
                  Reset(Busy, 1) == Idle
                }
              }
            }
            """),
        ("Use.trulic", """
            module Test.Use

            import Test.Lib { Phase }

            error Retry {
              GaveUp
            }

            shape Job {
              Status: Phase
              Tries: Integer

              transitions on Status {
                Reset(limit: Integer)
                  check limit < 3 rejects Retry.GaveUp
                  with { Tries: limit }

                verify "job" {
                  Reset(Job { Status: Phase.Busy, Tries: 0 }, 1, 2) is { Status: Phase.Idle, Tries: 2 }
                  Reset(Job { Status: Phase.Busy, Tries: 0 }, 1, 3) rejects Retry.GaveUp
                }
              }
            }
            """));

    /// <summary>A block that re-checks its record splits <c>Apply</c> into a
    /// check over <c>Apply__Body</c>, so an error of that name is spelled from
    /// <c>global::</c> too.</summary>
    [Fact]
    public void AnErrorNamedLikeTheSplitApply_Runs() => AssertRuns(("Body.trulic", """
        module Test.Body

        error Apply__Body {
          Spare
        }

        shape Door {
          N: Integer
          check N >= 0 rejects Apply__Body.Spare

          transitions {
            init { N: 0 }

            Go(n: Integer) {
              _ => with { N: n } when n >= 0 && n < 3
              otherwise rejects Apply__Body.Spare
            }

            verify "door" {
              Go(Door { N: 0 }, 1) is { N: 1 }
              Go(Door { N: 0 }, 3) rejects Apply__Body.Spare
              Go(Door { N: 0 }, -1) rejects Apply__Body.Spare
            }
          }
        }

        pure Make(a: Integer): Integer
          rejects Apply__Body
          verify "make" {
            (1) == 1
            (-1) rejects Apply__Body.Spare
          }
        {
          let d = Door { N: a };
          return d.N;
        }
        """));

    /// <summary>
    /// A function emits more than its own method into the functions class:
    /// the body its entry check calls (<c>F__Body</c>, when it takes a checked
    /// record), an extern's implementation (<c>F__Impl</c>) and the union of a
    /// clause with several owners (<c>FRejection</c>). An error of each name,
    /// named in that class, is spelled from <c>global::</c> (PR E, Copilot
    /// CP-E1).
    /// </summary>
    [Theory]
    [InlineData("F__Body")]
    [InlineData("F__Impl")]
    [InlineData("FRejection")]
    public void AnErrorNamedLikeAGeneratedFunctionMember_Runs(string member) => AssertRuns(member switch
    {
        "F__Body" => [("Body.trulic", """
            module Test.Body

            shape Box {
              N: Integer
              check N >= 0 rejects Negative("a count is never negative")
            }

            error F__Body {
              Spare
            }

            pure F(b: Box): Integer
              rejects F__Body
              check b.N != 5 rejects F__Body.Spare
              verify "f" {
                (Box { N: 1 }) == 1
                (Box { N: 5 }) rejects F__Body.Spare
              }
            {
              return b.N;
            }

            pure Make(a: Integer): Integer
              rejects Box.Negative
              verify "make" {
                (1) == 1
                (-1) rejects Box.Negative
              }
            {
              let b = Box { N: a };
              return b.N;
            }
            """)],
        "F__Impl" => [("Ext.trulic", """
            extern module Test.Ext impl "Ext.impl.cs"

            error F__Impl {
              Bad
            }

            public extern F(n: Integer): Result<Integer, F__Impl>
              verify "f" {
                (1) == 1
              }
            """), ("Ext.impl.cs", """
            namespace Test.Ext;

            public static partial class ExtFunctions
            {
                private static partial global::Trulic.Runtime.Result<long, global::Test.Ext.F__Impl> F__Impl(long n) =>
                    global::Trulic.Runtime.Result.Ok<long, global::Test.Ext.F__Impl>(n);
            }
            """)],
        _ => [("Rej.trulic", """
            module Test.Rej

            error E {
              Zero
            }

            error FRejection {
              Spare
            }

            pure F(a: Integer): Integer
              rejects E | FRejection
              check a >= 0 rejects E.Zero
              check a != 5 rejects FRejection.Spare
              verify "f" {
                (1) == 1
                (-1) rejects E.Zero
                (5) rejects FRejection.Spare
              }
            {
              return a;
            }
            """)],
    });

    /// <summary>
    /// The kind axis holds every declaration that names a type in C# by its
    /// own name. Every <c>*Decl</c> node of the syntax tree is a type
    /// declaration on the axis or is named below with the reason it is not, so
    /// a new declaration kind fails here until it is placed.
    /// </summary>
    [Fact]
    public void KindAxis_HoldsEveryTypeDeclarationNamedByItsOwnName()
    {
        var onAxis = new Dictionary<Type, string>
        {
            [typeof(TypeAliasDecl)] = "alias",
            [typeof(ShapeDecl)] = "shape",
            [typeof(EntityDecl)] = "entity",
            [typeof(UnionDecl)] = "union",
            [typeof(ErrorDecl)] = "error",
            [typeof(EnumDecl)] = "enum",
        };
        var notOnAxis = new Dictionary<Type, string>
        {
            [typeof(TraitDecl)] = "emits as I<Name>, which no function shares",
            [typeof(TagDecl)] = "emits as <Name>Attribute, which no function shares",
            [typeof(FunctionDecl)] = "the function side of the pair",
            [typeof(ModuleDecl)] = "a module, not a declaration in one",
            [typeof(ImportDecl)] = "names a module",
            [typeof(FieldDecl)] = "a member of a record",
            [typeof(ParamDecl)] = "a parameter",
            [typeof(ProjectionDecl)] = "retired; analysis drops it (TRULIC2160)",
        };
        var declarations = typeof(AstNode).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(AstNode)) && t.Name.EndsWith("Decl", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            declarations.Select(t => t.Name),
            onAxis.Keys.Concat(notOnAxis.Keys).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(Kinds.Order(StringComparer.Ordinal), onAxis.Values.Order(StringComparer.Ordinal));
        Assert.Equal(Kinds.Length * UseNames.Length, FunctionUses.Count);
        Assert.Equal(Kinds.Length * UseNames.Length, EntryUses.Count);
    }

    private sealed record Seen(string Code, DiagnosticSeverity Severity, int Line, int Column, string Message);

    private static List<Seen> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Select(d => new Seen(d.Code, d.Severity, d.Location.Line, d.Location.Column, d.Message))
            .ToList();

    /// <summary>The diagnostics of <paramref name="left"/> that
    /// <paramref name="right"/> does not hold, counted as a multiset.</summary>
    private static List<Seen> Difference(IEnumerable<Seen> left, IEnumerable<Seen> right)
    {
        var rest = right.ToList();
        var extra = new List<Seen>();
        foreach (var seen in left)
            if (!rest.Remove(seen))
                extra.Add(seen);
        return extra;
    }

    /// <summary>A module with no control: every row and every generated
    /// claim Verified.</summary>
    private void AssertRuns(params (string File, string Source)[] modules)
    {
        var run = Run("fact", modules);
        AssertRowsVerified(run, modules);
        Assert.All(Claims(run), c => Assert.True(c.State == VerificationState.Verified, $"{c.Entry}: {c.State} {c.Reason}"));
    }

    private VerifyRun Run(string folder, params (string File, string Source)[] modules) =>
        RunIn(_root, folder, modules);

    private static VerifyRun RunIn(string root, string folder, params (string File, string Source)[] modules)
    {
        var directory = Path.Combine(root, folder);
        Directory.CreateDirectory(directory);
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(directory, file), source.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(directory);
    }

    private static void AssertRowsVerified(VerifyRun run, params (string File, string Source)[] modules)
    {
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => $"{d.Code} {d.Message}")));
        var authored = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(
            modules.Where(m => m.File.EndsWith(".trulic", StringComparison.Ordinal)).Sum(m => AuthoredRowCount(m.Source)),
            authored.Count);
        Assert.All(authored, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private sealed record Claim(string Entry, VerificationState State, VerificationFailureReason? Reason)
    {
        public string Key => $"{Entry} {State} {Reason}";
    }

    /// <summary>The generated claims of a run, ordered by identity.</summary>
    private static List<Claim> Claims(VerifyRun run) =>
        run.Results.Where(r => r.Claim != ModuleVcClaim.None)
            .Select(r => new Claim(r.EntryName, r.State, r.Reason))
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .ToList();

    /// <summary>The claims the pair moves on purpose. Beside <c>pure X</c>,
    /// <c>X(a)</c> is the function's call, so the value that lands in the
    /// alias is the call's result (column 14), not the alias call's argument
    /// (column 16) as in the control (§3.5.1).</summary>
    private static readonly Dictionary<(string Beside, string Kind, string Use, string Entry), string> MovedClaims = new()
    {
        [("function", "alias", "construction", "vc.landing.Use.X.13.16")] = "vc.landing.Use.X.13.14",
    };

    /// <summary>A claim of the control under the paired name: the entry
    /// <c>Z</c> is <c>X</c>.</summary>
    private static string Renamed(string entry) =>
        string.Join(".", entry.Split('.').Select(segment => segment == "Z" ? "X" : segment));

    private static int AuthoredRowCount(string source) =>
        TrulicParser.Parse(source).Declarations.Sum(declaration => declaration switch
        {
            FunctionDecl fn => fn.VerifyBlocks.Sum(b => b.Assertions.Count),
            TypeAliasDecl alias => alias.VerifyBlocks.Sum(b => b.Assertions.Count),
            UnionDecl { Transitions: { } t } => t.VerifyBlocks.Sum(b => b.Assertions.Count),
            ShapeDecl { Transitions: { } t } => t.VerifyBlocks.Sum(b => b.Assertions.Count),
            EntityDecl { Transitions: { } t } => t.VerifyBlocks.Sum(b => b.Assertions.Count),
            _ => 0,
        });

    public abstract class PartBase : IDisposable
    {
        protected string Root { get; } =
            Path.Combine(Path.GetTempPath(), "trulic-same-named-" + Guid.NewGuid().ToString("N"));

        protected PartBase() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [GridPart]
    public sealed class Cell_BesideASameNamedMember_HasItsTrulicOutcome_Part0 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(SameNamedTypeAndFunctionGridTests.Cells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_BesideASameNamedMember_HasItsTrulicOutcome(string beside, string kind, string use) =>
            SameNamedTypeAndFunctionGridTests.Cell_BesideASameNamedMember_HasItsTrulicOutcome(Root, beside, kind, use);
    }

    [GridPart]
    public sealed class Cell_BesideASameNamedMember_HasItsTrulicOutcome_Part1 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(SameNamedTypeAndFunctionGridTests.Cells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_BesideASameNamedMember_HasItsTrulicOutcome(string beside, string kind, string use) =>
            SameNamedTypeAndFunctionGridTests.Cell_BesideASameNamedMember_HasItsTrulicOutcome(Root, beside, kind, use);
    }

    [GridPart]
    public sealed class Cell_BesideASameNamedMember_HasItsTrulicOutcome_Part2 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(SameNamedTypeAndFunctionGridTests.Cells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_BesideASameNamedMember_HasItsTrulicOutcome(string beside, string kind, string use) =>
            SameNamedTypeAndFunctionGridTests.Cell_BesideASameNamedMember_HasItsTrulicOutcome(Root, beside, kind, use);
    }

    [GridPart]
    public sealed class Cell_BesideASameNamedMember_HasItsTrulicOutcome_Part3 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(SameNamedTypeAndFunctionGridTests.Cells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_BesideASameNamedMember_HasItsTrulicOutcome(string beside, string kind, string use) =>
            SameNamedTypeAndFunctionGridTests.Cell_BesideASameNamedMember_HasItsTrulicOutcome(Root, beside, kind, use);
    }
}
