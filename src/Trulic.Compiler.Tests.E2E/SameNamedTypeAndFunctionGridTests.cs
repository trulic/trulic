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
/// A type and a function may share a name: the language keeps two declaration
/// namespaces ("Outcome owners and entry domains" in the language reference).
/// The grid crosses each declared-type kind with each use of the type, every
/// cell beside <c>pure X</c>. A legal cell analyses clean, compiles and runs
/// every row Verified; a refused cell gets the Trulic diagnostic it gets
/// without the function. Before the fix, twelve legal cells reached the host
/// as "'CellFunctions.X(long)' is a method": the functions class spelled the
/// type by its bare name, which there means the method.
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

    private const string Function = """
        pure X(a: Integer): Integer
          verify "fn" {
            (1) == 1
          }
        { return a; }
        """;

    /// <summary>The declaration of each kind, named <c>X</c>. A shape and an
    /// entity that a use rejects with carry a check; one that no row can
    /// reject carries none, so its check owes no row.</summary>
    private static string Declaration(string kind, bool checkedRecord) => kind switch
    {
        "alias" => """
            type X: Integer
              check value > 0 rejects NonPositive("a count is positive")
            """,
        "shape" or "entity" => $$"""
            {{(kind == "shape" ? "shape" : "entity")}} X {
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

    /// <summary>A record built from <c>a</c>, so a row can reach its check.</summary>
    private static string Record(string kind) => kind == "entity" ? "X { Id: 1, N: a }" : "X { N: a }";

    /// <summary>A function that rejects with the type's check, so the
    /// check's false side has its row.</summary>
    private static string Make(string kind) => kind switch
    {
        "alias" => """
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
            """,
        _ => $$"""
            pure Make(a: Integer): Integer
              rejects X.Negative
              verify "make" {
                (1) == 1
                (-1) rejects X.Negative
              }
            {
              let s = {{Record(kind)}};
              return s.N;
            }
            """,
    };

    /// <summary>
    /// The uses of the type, by kind. <c>member</c> reads a member through
    /// the type's name (a case, an example; an alias has no member a body
    /// reads, so its cell lands a value in it); <c>construction</c> builds a
    /// value of it; <c>rejection</c> rejects with it, in a check and a
    /// <c>reject</c>; <c>match</c> names it in a pattern. A null expectation
    /// is a legal cell; a code list is the refusal the cell gets with or
    /// without the function.
    /// </summary>
    private static readonly Dictionary<(string Kind, string Use), (string Source, string[]? Refused)> Uses = new()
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
        [("alias", "construction")] = ("""
            pure Use(a: Integer): Integer
              rejects X.NonPositive
              verify "use" {
                (1) == 1
                (0) rejects X.NonPositive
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

    private static readonly string[] Kinds = ["alias", "shape", "entity", "union", "error", "enum"];

    private static readonly string[] UseNames = ["member", "construction", "rejection", "match"];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in Kinds)
        foreach (var use in UseNames)
            data.Add(kind, use);
        return data;
    }

    /// <summary>The module of a cell: the type, a function that rejects with
    /// its check where it has one a row reaches only through construction,
    /// the use, and <c>pure X</c> when <paramref name="withFunction"/>.</summary>
    private static string Module(string kind, string use, bool withFunction)
    {
        var checkedRecord = use is "construction" or "rejection";
        var parts = new List<string> { "module Test.Cell", Declaration(kind, checkedRecord) };
        if (withFunction)
            parts.Add(Function);
        if (use == "rejection" && kind is "shape" or "entity" || kind == "alias" && use is "rejection" or "match")
            parts.Add(Make(kind));
        parts.Add(Uses[(kind, use)].Source);
        return (string.Join("\n\n", parts) + "\n").ReplaceLineEndings("\n");
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_BesideASameNamedFunction_HasItsTrulicOutcome(string kind, string use)
    {
        var refused = Uses[(kind, use)].Refused;
        var source = Module(kind, use, withFunction: true);

        // The function changes no analysis outcome: the cell without it has
        // the same errors.
        Assert.Equal(ErrorCodes(Module(kind, use, withFunction: false)), ErrorCodes(source));
        if (refused is not null)
        {
            Assert.Equal(refused, ErrorCodes(source));
            return;
        }

        AssertRuns(source);
    }

    /// <summary>The module of the report (#1374, F2): an error and a
    /// function of one name, the function rejecting with it.</summary>
    [Fact]
    public void TheReportedModule_Runs() => AssertRuns("""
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
        """);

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
        Assert.Equal(Kinds.Length * UseNames.Length, Uses.Count);
    }

    private static string[] ErrorCodes(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

    private void AssertRuns(string source)
    {
        File.WriteAllText(Path.Combine(_root, "Cell.trulic"), source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.Run(_root);

        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => $"{d.Code} {d.Message}")));
        var authored = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(AuthoredRowCount(source), authored.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static int AuthoredRowCount(string source) =>
        TrulicParser.Parse(source).Declarations.Sum(declaration => declaration switch
        {
            FunctionDecl fn => fn.VerifyBlocks.Sum(b => b.Assertions.Count),
            TypeAliasDecl alias => alias.VerifyBlocks.Sum(b => b.Assertions.Count),
            _ => 0,
        });
}
