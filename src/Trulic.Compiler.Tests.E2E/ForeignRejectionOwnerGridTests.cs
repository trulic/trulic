using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A check may reject with a rejection that another declaration owns: a
/// member of a declared error, or an inline rejection of another alias or
/// record, written <c>Code.Low</c> (language reference §4.2: where no clause
/// closes the set, the owner the head names is the error it raises). The grid
/// crosses the owner the head names with the position of the check. A cell
/// that analysis accepts compiles, runs every row Pass, and, where the check
/// belongs to a type, the type's <c>Create</c> returns the head's rejection.
/// A transition rejects only with a declared error (TRULIC2103), so its cells
/// of another owner are that refusal.
/// </summary>
public sealed class ForeignRejectionOwnerGridTests
{
    private static readonly string[] Owners =
        ["declared error", "alias", "record", "imported alias", "imported alias, qualified head"];

    private static readonly string[] Positions =
        [
            "shape", "entity", "alias", "shape with its own rejection", "function", "transition",
            "handling form, one owner", "handling form",
        ];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var owner in Owners)
            foreach (var position in Positions)
                data.Add(owner, position);
        return data;
    }

    private static string? Refusal(string owner, string position) =>
        position == "transition" && owner != "declared error" ? "TRULIC2103" : null;

    [Fact]
    public void ThePopulation_IsEveryOwnerAtEveryPosition()
    {
        var outcomes = Cells().GroupBy(row => Refusal((string)row[0], (string)row[1]) ?? "clean")
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(
            new Dictionary<string, int> { ["clean"] = 36, ["TRULIC2103"] = 4 }.OrderBy(p => p.Key),
            outcomes.OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACheck_RejectsWithTheRejectionItsHeadNames(string owner, string position)
    {
        var sources = Sources(owner, position);
        if (Refusal(owner, position) is { } code)
        {
            var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => (d.Code, d.Message))
                .ToList();
            var ownerName = OwnerName(owner);
            Assert.Equal(
                [(code, $"Transition in entity 'Job' rejects '{ownerName}', which is not a declared error union; "
                    + $"a transition's rejection type must be an 'error' declaration — declare '{ownerName}' as an 'error'")],
                errors);
            return;
        }

        var (assembly, rows) = CompileAndRun(sources);
        Assert.Equal(Enumerable.Repeat("Pass", RowCount(owner, position)), rows);
        if (CreateRefusal(position) is not { } refused)
            return;
        var type = assembly.GetTypes().Single(t => t.Name == refused.Type && t.DeclaringType is null);
        var create = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        var outcome = AliasLandingE2ETests.Outcome(create.Invoke(null, refused.Arguments));
        Assert.False(outcome.IsOk);
        var payload = outcome.Payload!;
        if (position is "shape with its own rejection" or "handling form")
        {
            Assert.Equal("CreateRejection", payload.GetType().BaseType!.Name);
            payload = payload.GetType().GetProperty("Kind")!.GetValue(payload)!;
        }
        Assert.Equal("Low", payload.GetType().Name);
        Assert.Contains(OwnerName(owner), payload.GetType().FullName!.Split('.', '+'));
    }

    private static string OwnerName(string owner) => owner switch
    {
        "declared error" => "E",
        "record" => "Acct",
        _ => "Code",
    };

    /// <summary>The head the check writes.</summary>
    private static string Head(string owner) => owner == "imported alias, qualified head"
        ? "L.Code.Low"
        : $"{OwnerName(owner)}.Low";

    /// <summary>The spelling the clause and the rows write: a clause takes
    /// no module qualifier, so the qualified cell imports the alias by
    /// name as well.</summary>
    private static string Clause(string owner) => $"{OwnerName(owner)}.Low";

    private static (string Type, object[] Arguments)? CreateRefusal(string position) => position switch
    {
        "shape" or "entity" => ("Box", [1L, 0L]),
        "shape with its own rejection" => ("Box", [0L]),
        "alias" or "handling form, one owner" or "handling form" => ("Other", [0L]),
        _ => null,
    };

    private static int RowCount(string owner, string position) =>
        (owner == "declared error" ? 0 : 2) + position switch
        {
            "shape with its own rejection" => 3,
            "handling form, one owner" => 4,
            "handling form" => 6,
            _ => 2,
        };

    private const string Code = """
        type Code: Integer
          check value > 0 rejects Low
          verify "code" {
            (1) == 1
            (0) rejects Low
          }

        """;

    /// <summary>The declaration of the owner the head names, where the
    /// module of the check declares it.</summary>
    private static string OwnerDeclarations(string owner) => owner switch
    {
        "declared error" => "error E {\n  Low\n}\n\n",
        "alias" => Code,
        "record" => """
            shape Acct {
              B: Integer
              check B > 0 rejects Low
            }

            pure MakeAcct(b: Integer): Integer
              rejects Acct.Low
              verify "acct" {
                (1) == 1
                (0) rejects Acct.Low
              }
            {
              let a = Acct { B: b };
              return a.B;
            }

            """,
        _ => "",
    };

    private static List<string> Sources(string owner, string position)
    {
        var head = Head(owner);
        var clause = Clause(owner);
        var imported = owner.StartsWith("imported", StringComparison.Ordinal);
        var declarations = OwnerDeclarations(owner);
        var import = owner switch
        {
            "imported alias" => "import Fro.Lib\n\n",
            "imported alias, qualified head" => "import Fro.Lib as L { Code }\n\n",
            _ => "",
        };
        var body = position switch
        {
            "shape" or "entity" => $$"""
                {{position}} Box {
                  Id: Integer
                  N: Integer
                  check N > 0 rejects {{head}}
                }

                pure F(n: Integer): Integer
                  rejects {{clause}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  let b = Box { Id: 1, N: n };
                  return b.N;
                }
                """,
            "shape with its own rejection" => $$"""
                shape Box {
                  N: Integer
                  check N < 10 rejects Big
                  check N > 0 rejects {{head}}
                }

                pure F(n: Integer): Integer
                  rejects {{clause}} | Box.Big
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                    (10) rejects Box.Big
                  }
                {
                  let b = Box { N: n };
                  return b.N;
                }
                """,
            "alias" => $$"""
                type Other: Integer
                  check value > 0 rejects {{head}}

                pure F(n: Integer): Other
                  rejects {{clause}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  return n;
                }
                """,
            "handling form" => $$"""
                type Other: Integer
                  check value < 100 rejects Big
                  check value > 0 rejects {{head}}
                  verify "other" {
                    (1) == 1
                    (0) rejects {{clause}}
                    (100) rejects Big
                  }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                    (100) == -2
                  }
                {
                  return match Other(i) {
                    {{clause}} => -1
                    Other.Big => -2
                    o => o.Value
                  };
                }
                """,
            "handling form, one owner" => $$"""
                type Other: Integer
                  check value > 0 rejects {{head}}
                  verify "other" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                  }
                {
                  return match Other(i) {
                    {{clause}} => -1
                    o => o.Value
                  };
                }
                """,
            "transition" => $$"""
                union Phase {
                  Open
                  Done
                }

                entity Job {
                  Id: Integer
                  Status: Phase

                  transitions on Status {
                    Finish(n: Integer): Open => Done
                      check n > 0 rejects {{head}}

                    verify "finish" {
                      Finish(Job.Fresh, 1) is { Status: Phase.Done }
                      Finish(Job.Fresh, 0) rejects {{clause}}
                    }
                  }

                  example Fresh {
                    Id: 1
                    Status: Phase.Open
                  }
                }
                """,
            "function" => $$"""
                pure F(n: Integer): Integer
                  rejects {{clause}}
                  check n > 0 rejects {{head}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  return n;
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
        };
        var sources = new List<string> { $"module Fro.An\n\n{import}{declarations}{body}\n" };
        if (imported)
            sources.Add($"module Fro.Lib\n\n{Code}");
        return sources;
    }

    private static readonly string[] CrossModuleOwners = ["declared error", "alias", "record"];

    /// <summary>How the module of the <c>match</c> imports the module that
    /// declares the alias and the owner its check names. A whole import lets
    /// the arm name the owner bare; an import that leaves the owner out
    /// names it through the import's qualifier. The owner may also come from
    /// a third module that the module of the <c>match</c> does not import;
    /// the arm then names the kind bare.</summary>
    private static readonly string[] CrossModuleImports =
        [
            "whole import", "import that hides the owner", "import that hides the owner, one owner",
            "owner from a module the consumer does not import",
        ];

    public static TheoryData<string, string> CrossModuleCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var owner in CrossModuleOwners)
            foreach (var import in CrossModuleImports)
                data.Add(owner, import);
        return data;
    }

    [Fact]
    public void TheCrossModulePopulation_IsEveryOwnerUnderEveryImport() =>
        Assert.Equal(12, CrossModuleCells().Count);

    /// <summary>
    /// The handling form over an alias of another module: the alias's check
    /// names the owner in the alias's module, and the arm names the kind in
    /// the module of the <c>match</c>, through any import of the alias's
    /// module, also one that leaves the owner out ("Qualified names": an arm
    /// of the handling form follows the general qualifier rule, as over a
    /// function call). Every cell compiles and runs every row Pass.
    /// </summary>
    [Theory]
    [MemberData(nameof(CrossModuleCells))]
    public void AHandlingFormOverAnAliasOfAnotherModule_TakesTheKindItsCheckNames(string owner, string import)
    {
        var name = OwnerName(owner);
        var twoOwners = import != "import that hides the owner, one owner";
        var other = twoOwners
            ? $$"""
                type Other: Integer
                  check value < 100 rejects Big
                  check value > 0 rejects {{name}}.Low
                  verify "other" {
                    (1) == 1
                    (0) rejects {{name}}.Low
                    (100) rejects Big
                  }

                """
            : $$"""
                type Other: Integer
                  check value > 0 rejects {{name}}.Low
                  verify "other" {
                    (1) == 1
                    (0) rejects {{name}}.Low
                  }

                """;
        var thirdModule = import == "owner from a module the consumer does not import";
        var (importLine, arm) = import switch
        {
            "whole import" => ("import Fro.Lib", $"{name}.Low"),
            _ when thirdModule => ("import Fro.Lib { Other }", "Low"),
            _ => ("import Fro.Lib as L { Other }", $"L.{name}.Low"),
        };
        var g = twoOwners
            ? $$"""
                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                    (100) == -2
                  }
                {
                  return match Other(i) {
                    {{arm}} => -1
                    Other.Big => -2
                    o => o.Value
                  };
                }
                """
            : $$"""
                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                  }
                {
                  return match Other(i) {
                    {{arm}} => -1
                    o => o.Value
                  };
                }
                """;
        List<string> sources = thirdModule
            ?
            [
                $"module Fro.An\n\n{importLine}\n\n{g}\n",
                $"module Fro.Lib\n\nimport Fro.Base {{ {name} }}\n\n{other}",
                $"module Fro.Base\n\n{OwnerDeclarations(owner)}",
            ]
            : [$"module Fro.An\n\n{importLine}\n\n{g}\n", $"module Fro.Lib\n\n{OwnerDeclarations(owner)}{other}"];
        var (_, rows) = CompileAndRun(sources);
        Assert.Equal(
            Enumerable.Repeat("Pass", (owner == "declared error" ? 0 : 2) + (twoOwners ? 6 : 4)), rows);
    }

    private const string CrossModuleOther = """
        type Other: Integer
          check value < 100 rejects Big
          check value > 0 rejects Code.Low
          verify "other" {
            (1) == 1
            (0) rejects Code.Low
            (100) rejects Big
          }

        """;

    /// <summary>
    /// An arm that names a same-spelled owner of the module of the
    /// <c>match</c> names another declaration than the one the alias's check
    /// names. An alias's own rejections are variants of the alias, so the
    /// refusal is the one a declared error draws (TRULIC2098), naming both
    /// declarations, never "a type with no variants".
    /// </summary>
    [Theory]
    [InlineData("declared error")]
    [InlineData("alias")]
    public void AnArmNamingASameSpelledOwnerOfThisModule_NamesBothDeclarations(string owner)
    {
        var code = owner == "alias" ? Code : "error Code {\n  Low\n}\n\n";
        var sources = new List<string>
        {
            $$"""
            module Fro.An

            import Fro.Lib { Other }

            {{code}}pure G(i: Integer): Integer
              verify "g" {
                (5) == 5
                (0) == -1
                (100) == -2
              }
            {
              return match Other(i) {
                Code.Low => -1
                Other.Big => -2
                o => o.Value
              };
            }
            """,
            $"module Fro.Lib\n\n{code}{CrossModuleOther}",
        };
        var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message))
            .ToList();
        Assert.Equal(
            [("TRULIC2098", "Pattern 'Low' is a variant of 'Fro.An.Code', not of 'Fro.Lib.Code' — the declared union of "
                + "match subject 'Other(i)'. The arm can never match; they are different declarations that share a name "
                + "— the pattern must name a variant of 'Fro.Lib.Code' or remove it.")],
            errors);
    }

    /// <summary>
    /// Over a subject of a union, an arm qualified by an alias names one of
    /// the alias's own rejections: a variant of the alias, not of the
    /// subject's union (TRULIC2098), never "a type with no variants".
    /// </summary>
    [Fact]
    public void AnArmNamingAnAliasRejection_OverAUnion_IsAVariantOfTheAlias()
    {
        var source = $$"""
            module Fro.An

            {{Code}}union Shape {
              Low
              High
            }

            pure G(s: Shape): Integer
              verify "g" {
                (Shape.High) == 0
              }
            {
              return match s {
                Code.Low => 1
                _ => 0
              };
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message))
            .ToList();
        Assert.Equal(
            [("TRULIC2098", "Pattern 'Low' is a variant of 'Code', not of 'Shape' — the declared union of match "
                + "subject 's'. The arm can never match; qualify it with 'Shape' or remove it.")],
            errors);
    }

    /// <summary>
    /// A kind arm spelled <c>Owner.Variants.Kind</c> by its author names
    /// nothing (TRULIC2157): only the spelling the rewriter writes, once the
    /// arm's qualifier names the owner, is read against the owner the
    /// handling form carries. Over a function call, an alias call of this
    /// module, and an alias call of another module whose owner the import
    /// leaves out.
    /// </summary>
    [Theory]
    [InlineData("function call")]
    [InlineData("alias call")]
    [InlineData("alias call of another module")]
    public void AKindArmItsAuthorSpellsThroughVariants_NamesNothing(string subject)
    {
        var sources = subject switch
        {
            "function call" => new List<string>
            {
                """
                module Fro.An

                error MathError {
                  Bad
                }

                pure F(i: Integer): Integer
                  rejects MathError.Bad
                  verify "f" {
                    (1) == 1
                    (0) rejects MathError.Bad
                  }
                {
                  if (i == 0) { reject MathError.Bad; }
                  return i;
                }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                  }
                {
                  return match F(i) {
                    Junk.MathError.Variants.Bad => -1
                    o => o
                  };
                }
                """,
            },
            "alias call" => new List<string>
            {
                $$"""
                module Fro.An

                {{Code}}pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                  }
                {
                  return match Code(i) {
                    Junk.Code.Variants.Low => -1
                    o => o.Value
                  };
                }
                """,
            },
            _ => new List<string>
            {
                """
                module Fro.An

                import Fro.Lib as L { Other }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                    (100) == -2
                  }
                {
                  return match Other(i) {
                    Junk.Code.Variants.Low => -1
                    Other.Big => -2
                    o => o.Value
                  };
                }
                """,
                $"module Fro.Lib\n\n{Code}{CrossModuleOther}",
            },
        };
        var written = subject == "function call" ? "Junk.MathError.Variants.Bad" : "Junk.Code.Variants.Low";
        var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message))
            .ToList();
        Assert.Equal([("TRULIC2157", $"`{written}` names nothing here")], errors);
    }

    /// <summary>
    /// A local alias beside an import of a same-named one is TRULIC2003. When
    /// the alias's checks then name both, the handling form has two owners
    /// of one name; an arm qualified by that name is judged against neither,
    /// so it draws no second refusal: none that names its own owner as
    /// foreign (TRULIC2098), and, where both owners declare the arm's kind,
    /// none that calls the qualified arm ambiguous (TRULIC2170).
    /// </summary>
    [Theory]
    [InlineData("High")]
    [InlineData("Low")]
    public void TwoOwnersOfOneName_InAModuleTheConflictRefuses_AddNoRefusalAtTheArm(string localKind)
    {
        var sources = new List<string>
        {
            $$"""
            module Fro.An

            import Fro.Lib as L

            type Code: Integer
              check value < 100 rejects {{localKind}}
              verify "c" {
                (1) == 1
                (100) rejects {{localKind}}
              }

            type Mine: Integer
              check value < 100 rejects Code.{{localKind}}
              check value > 0 rejects L.Code.Low
              verify "m" {
                (1) == 1
                (100) rejects Code.{{localKind}}
                (0) rejects L.Code.Low
              }

            pure G(i: Integer): Integer
              verify "g" {
                (5) == 5
                (0) == -1
                (100) == -2
              }
            {
              return match Mine(i) {
                L.Code.Low => -1
                Code.{{localKind}} => -2
                o => o.Value
                _ => 0
              };
            }
            """,
            $"module Fro.Lib\n\n{Code}",
        };
        var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message, d.Location.Line))
            .ToList();
        Assert.Equal(
            [("TRULIC2003", "Imported type 'Code' conflicts with an existing declaration", 3)],
            errors);
    }

    private const string CodeOfTwoRejections = """
        type Code: Integer
          check value > 0 rejects Low
          check value < 1000 rejects High
          verify "code" {
            (1) == 1
            (0) rejects Low
            (1000) rejects High
          }

        type Other: Integer
          check value < 100 rejects Big
          check value > 0 rejects Code.Low
          verify "other" {
            (1) == 1
            (0) rejects Code.Low
            (100) rejects Big
          }

        """;

    /// <summary>
    /// An owner that declares more rejections than the alias's checks name
    /// is narrowed to the ones they name: the handling form over the alias
    /// takes <c>Code.Low</c> and runs.
    /// </summary>
    [Fact]
    public void AnOwnerOfMoreRejections_IsHandledForTheOnesTheChecksName()
    {
        var (_, rows) = CompileAndRun(
        [
            $$"""
            module Fro.An

            {{CodeOfTwoRejections}}pure G(i: Integer): Integer
              verify "g" {
                (5) == 5
                (0) == -1
                (100) == -2
              }
            {
              return match Other(i) {
                Code.Low => -1
                Other.Big => -2
                o => o.Value
              };
            }
            """,
        ]);
        Assert.Equal(Enumerable.Repeat("Pass", 9), rows);
    }

    /// <summary>
    /// An arm that names a rejection the owner declares and the alias's
    /// checks never name can never match (TRULIC2100), and the message names
    /// the ones the checks name.
    /// </summary>
    [Fact]
    public void AnArmNamingARejectionTheChecksNeverName_CanNeverMatch()
    {
        var source = $$"""
            module Fro.An

            {{CodeOfTwoRejections}}pure G(i: Integer): Integer
              verify "g" {
                (5) == 5
                (0) == -1
                (100) == -2
              }
            {
              return match Other(i) {
                Code.Low => -1
                Code.High => -3
                Other.Big => -2
                o => o.Value
              };
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message))
            .ToList();
        Assert.Equal(
            [("TRULIC2100", "Pattern 'High' names a member of 'Code' that match subject 'Other(i)' never rejects with; "
                + "it rejects with Low. The arm can never match; name one of those or remove it.")],
            errors);
    }

    /// <summary>
    /// A kind an alias's own rejections do not hold, named through the alias
    /// over a subject of a union, is TRULIC2100, and the message calls the
    /// alias the type the pattern names, not a union.
    /// </summary>
    [Fact]
    public void AnArmNamingAKindTheAliasDoesNotReject_CallsTheAliasAType()
    {
        var source = $$"""
            module Fro.An

            {{Code}}union Shape {
              Low
              High
            }

            pure G(s: Shape): Integer
              verify "g" {
                (Shape.Low) == 0
              }
            {
              return match s {
                Code.High => 1
                _ => 0
              };
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message))
            .ToList();
        Assert.Equal(
            [("TRULIC2100", "Pattern 'High' is not a variant of 'Code', the type the pattern names. "
                + "The arm can never match; check the spelling or name a variant of 'Code'.")],
            errors);
    }

    /// <summary>
    /// A local alias beside an import of a same-named one is TRULIC2003, and
    /// that is the one error: the handling form reads the owner the check
    /// names through its qualifier, the imported alias, so its arm draws no
    /// second refusal.
    /// </summary>
    [Fact]
    public void ALocalAliasBesideAnImportedOne_IsTheOneConflict()
    {
        var sources = new List<string>
        {
            """
            module Fro.An

            import Fro.Lib as L

            type Code: Integer
              check value < 50 rejects Low
              verify "local code" {
                (1) == 1
                (50) rejects Low
              }

            type Other: Integer
              check value > 0 rejects L.Code.Low

            pure G(i: Integer): Integer
              verify "g" {
                (5) == 5
                (0) == -1
              }
            {
              return match Other(i) {
                L.Code.Low => -1
                o => o.Value
              };
            }
            """,
            $"module Fro.Lib\n\n{Code}",
        };
        var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message, d.Location.Line))
            .ToList();
        Assert.Equal(
            [("TRULIC2003", "Imported type 'Code' conflicts with an existing declaration", 3)],
            errors);
    }

    /// <summary>Analyses, emits, compiles and runs every row of the
    /// modules; the rows' outcomes in manifest order.</summary>
    private static (Assembly Assembly, List<string> Rows) CompileAndRun(IReadOnlyList<string> sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignRejectionOwner_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, stream, emitted, "The cell did not compile");
        var assembly = Assembly.Load(stream.ToArray());
        var rows = EmittedManifest.EntriesIn(assembly)
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return context.Outcome == VerifyOutcome.Pass ? "Pass" : $"{entry.Name}: {context.Outcome} {context.Message}";
            })
            .ToList();
        return (assembly, rows);
    }
}
