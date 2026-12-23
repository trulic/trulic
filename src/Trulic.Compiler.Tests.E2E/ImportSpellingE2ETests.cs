using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>An import reaches only the names it lists, through the spellings it declares (ADR-0070): an alias
/// replaces the module's last segment, a qualifier reaches no left-out type, a case is never read through
/// <c>Variants</c>, and an alias reaches a type that a local declaration shadows bare. Each refusal carries the fix
/// that <c>trulic compile fix</c> applies, and the fixed module runs.</summary>
public class ImportSpellingE2ETests
{
    private const string Library = """
        module Hf.Lib

        union Fig {
          Circle(R: Integer)
          Square(S: Integer)
        }

        error MathError {
          Bad(Why: Integer)
        }

        pure Make(n: Integer): Fig
        {
          return Fig.Circle(n)

          verify "make" {
            (1) == Fig.Circle(1)
          }
        }

        pure Risky(n: Integer): Integer
          rejects MathError
          check n != 0 rejects MathError.Bad(n)
        {
          return n

          verify "risky" {
            (1) == 1
            (0) rejects MathError.Bad(0)
          }
        }

        shape Box {
          W: Integer
        }

        private shape Secret {
          K: Integer
        }

        pure Pick(n: Integer): MathError
        {
          return MathError.Bad(n)

          verify "pick" {
            (1) == MathError.Bad(1)
          }
        }
        """;

    private static string App(string imports, string body, string rows) => $$"""
        module Hf.App

        {{imports}}

        pure Area(n: Integer): Integer
        {
          {{body}}

          verify "area" {
            {{rows}}
          }
        }
        """;

    private const string FigBody = """
        let made = Lib.Fig.Circle(n) == Lib.Make(n)
          let f = n > 0 ? Lib.Fig.Circle(n) : Lib.Fig.Square { S: 7 }
          return match f {
            Lib.Fig.Circle(r) => made ? r : 0
            Lib.Fig.Square { S: s } => s
          }
        """;

    private const string FigRows = "(2) == 2\n    (-1) == 7";

    private static List<Diagnostic> Analyze(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static List<string> Errors(params string[] sources) =>
        [.. Analyze(sources).Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")];

    /// <summary>Compiles the generated C# and runs each verify row of <paramref name="sources"/>.</summary>
    private static void AssertRuns(params string[] sources)
    {
        var rows = ListSlotElementGridTests.RunRows(sources, withActual: true, fullNames: true);
        Assert.Equal(sources.Sum(source => source.Split('\n').Count(line => line.TrimStart().StartsWith('('))), rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static string Replaced(string written) =>
        $"TRULIC2002 {written}: `import Hf.Lib as L` names the module `L`, not `Lib`";

    [Fact]
    public void AnAlias_ReplacesTheLastSegment_AndTheFixWritesIt()
    {
        var app = App("import Hf.Lib as L", FigBody, FigRows);

        Assert.Equal(
            [
                Replaced("(10,5) Qualified name 'Lib.Fig.Circle' is not defined"),
                Replaced("(11,5) Qualified name 'Lib.Fig.Square' is not defined"),
                Replaced("(7,14) Qualified name 'Lib.Fig.Circle' is not defined"),
                Replaced("(7,35) Qualified name 'Lib.Make' is not defined"),
                Replaced("(8,19) Qualified name 'Lib.Fig.Circle' is not defined"),
                Replaced("(8,39) Qualified name 'Lib.Fig.Square' is not defined"),
            ],
            Errors(Library, app).Order(StringComparer.Ordinal));

        var fixedApp = app.Replace("Lib.Fig", "L.Fig", StringComparison.Ordinal)
            .Replace("Lib.Make", "L.Make", StringComparison.Ordinal);
        var rewritten = QualifierSpellingRewriter.Rewrite([Library, app]);
        Assert.Equal((Library, 0), (rewritten[0].Output, rewritten[0].Applied));
        Assert.Equal((fixedApp, 6), (rewritten[1].Output, rewritten[1].Applied));
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([Library, fixedApp])[1].Applied);
        AssertRuns(Library, fixedApp);
    }

    /// <summary>The full path keeps naming an aliased import, and so does the last segment while another import of
    /// the module declares no alias.</summary>
    [Theory]
    [InlineData("import Hf.Lib as L", "Hf.Lib")]
    [InlineData("import Hf.Lib as L\nimport Hf.Lib", "Lib")]
    public void ASpellingAnImportStillDeclares_Runs(string imports, string spelling) =>
        AssertRuns(Library, App(imports, FigBody.Replace("Lib.", spelling + ".", StringComparison.Ordinal), FigRows));

    /// <summary>Two aliases of the module both replace its last segment, so the refusal names both and the fix,
    /// which cannot choose, writes nothing.</summary>
    [Fact]
    public void TwoAliases_NameBothAndWriteNoFix()
    {
        var app = App("import Hf.Lib as L\nimport Hf.Lib as K", "return Lib.Make(n) == K.Make(n) ? 1 : 0", "(1) == 1");

        var refusal = Assert.Single(Analyze(Library, app));
        Assert.Equal(
            "Qualified name 'Lib.Make' is not defined: `import Hf.Lib as K` and `import Hf.Lib as L` name the module `K` or `L`, not `Lib`",
            refusal.Message);
        Assert.Equal("write `K.Make` or `L.Make`; an import alias replaces the module's last segment", refusal.Help);
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([Library, app])[1].Applied);
    }

    /// <summary>A qualifier reaches only the names its import lists, in a value, a construction, a case pattern and
    /// a record pattern. The fix lists the type in the import whose qualifier is written.</summary>
    [Fact]
    public void AQualifier_ReachesNoLeftOutType_AndTheFixListsItInThatImport()
    {
        var app = App(
            "import Hf.Lib as L { Make }\nimport Hf.Lib as A { Risky }",
            """
            let f = n > 0 ? L.Fig.Circle(n) : A.Fig.Square { S: 7 }
              return match f {
                L.Fig.Circle(r) => r
                A.Fig.Square { S: s } => s
              }
            """,
            FigRows);

        var errors = Analyze(Library, app);
        Assert.Equal(
            [
                "(10,5) 'L.Fig.Circle' `import Hf.Lib as L { Make }` L",
                "(11,5) 'A.Fig.Square' `import Hf.Lib as A { Risky }` A",
                "(8,19) 'L.Fig.Circle' `import Hf.Lib as L { Make }` L",
                "(8,37) 'A.Fig.Square' `import Hf.Lib as A { Risky }` A",
            ],
            errors.Select(d =>
            {
                Assert.Equal(DiagnosticCodes.UndefinedSymbol, d.Code);
                var written = d.Message.Split('\'')[1];
                var import = d.Message.Split('`')[1];
                Assert.Equal(
                    $"Qualified name '{written}' is not defined: the import list of `{import}` leaves out `Fig`", d.Message);
                Assert.Equal(("Hf.Lib", "Fig"), (d.MissingImport!.Module, d.MissingImport.Name));
                return $"({d.Location.Line},{d.Location.Column}) '{written}' `{import}` {d.MissingImport.Qualifier}";
            }).Order(StringComparer.Ordinal));

        var fixedApp = app.Replace("as L { Make }", "as L { Make, Fig }", StringComparison.Ordinal)
            .Replace("as A { Risky }", "as A { Risky, Fig }", StringComparison.Ordinal);
        var rewritten = MissingImportRewriter.Rewrite([Library, app]);
        Assert.Equal(fixedApp, rewritten[1].Output);
        Assert.Equal(0, MissingImportRewriter.Rewrite([Library, fixedApp])[1].Applied);
        AssertRuns(Library, fixedApp);
    }

    /// <summary>A case is written after its owner. Each position that read one through <c>Variants</c> is
    /// <c>TRULIC2209</c>, and the fix drops the holder.</summary>
    [Theory]
    [InlineData("return Fig.Variants.Circle(n) == Make(n) ? 1 : 0", "(1) == 1", "Fig.Variants.Circle", 7, 10)]
    [InlineData("return Fig.Variants.Square { S: n } == Make(n) ? 1 : 0", "(1) == 0", "Fig.Variants.Square", 7, 10)]
    [InlineData("return L.Fig.Variants.Circle(n) == Make(n) ? 1 : 0", "(1) == 1", "L.Fig.Variants.Circle", 7, 10)]
    [InlineData("return match Make(n) {\n    Fig.Variants.Circle(r) => r\n    Fig.Square(s) => s\n  }", "(1) == 1", "Fig.Variants.Circle", 8, 5)]
    [InlineData("return match Make(n) {\n    Fig.Variants.Square { S: s } => s\n    Fig.Circle(r) => r\n  }", "(1) == 1", "Fig.Variants.Square", 8, 5)]
    [InlineData("return match Risky(n) {\n    MathError.Variants.Bad(w) => w\n    v => v\n  }", "(1) == 1\n    (0) == 0", "MathError.Variants.Bad", 8, 5)]
    public void ACaseReadThroughVariants_IsRefused_AndTheFixDropsTheHolder(
        string body, string rows, string written, int line, int column)
    {
        var app = App("import Hf.Lib as L { Fig, MathError, Make, Risky }", body, rows);

        var refusal = Assert.Single(Analyze(Library, app));
        var remedy = written.Replace(".Variants", "", StringComparison.Ordinal);
        Assert.Equal(
            (DiagnosticCodes.VariantsHolderSpelling, line, column,
                $"`{written}` reads the case through `Variants`, which only the generated C# declares; write `{remedy}`"),
            (refusal.Code, refusal.Location.Line, refusal.Location.Column, refusal.Message));

        var fixedApp = app.Replace(written, remedy, StringComparison.Ordinal);
        var rewritten = QualifierSpellingRewriter.Rewrite([Library, app]);
        Assert.Equal((fixedApp, 1), (rewritten[1].Output, rewritten[1].Applied));
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([Library, fixedApp])[1].Applied);
        AssertRuns(Library, fixedApp);
    }

    [Theory]
    [InlineData("Drawing", true)]
    [InlineData("Drawing", false)]
    [InlineData("L.Drawing", false)]
    [InlineData("L.Variants", false)]
    public void AliasPatterns_SelectTheUnionCaseInBothExecutors(string owner, bool local)
    {
        const string library = """
            module Hf.Lib
            union Fig { Circle(R: Integer), Square(S: Integer) }
            type Drawing: Fig
            type Variants: Fig
            """;
        var decisions = $$"""
            pure Size(fig: Fig): Integer
            {
              return match fig { {{owner}}.Circle(r) => r, Fig.Square(s) => s }

              verify "size" {
                (Fig.Circle(1)) == 1
                (Fig.Square(2)) == 2
              }
            }

            pure Area(fig: Fig): Integer
            {
              return match (fig, fig) { ({{owner}}.Circle(r), _) => r, (Fig.Square(s), _) => s }

              verify "area" {
                (Fig.Circle(3)) == 3
                (Fig.Square(4)) == 4
              }
            }
            """;
        string[] sources = local ? [library + "\n" + decisions]
            : [library, "module Hf.App\nimport Hf.Lib as L { Fig, Drawing, Variants }\n" + decisions];
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var modules = analysis.Modules.ToList();
        var paths = modules.Select(m => m.Name + ".trulic").ToArray();
        var emitted = ExecutionStage.Run(modules, paths, null, VerificationPipeline.BuildReferences(), null, default);
        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(4, emitted.Results.Count);
        Assert.All(emitted.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var comparison = CoreEvaluatorParity.Compare(emitted.Results, emitted.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 4 && comparison.Mismatches.Count == 0, comparison.Report);
    }

    /// <summary>A row that expects the payload of an error it names through an import qualifier checks each field, in
    /// both executors (#1982): a wrong field fails the row, alone or with the other field right. A <c>check … rejects</c>
    /// clause that builds the error compiles.</summary>
    [Theory]
    [InlineData("import Hf.Lib as L", "L.Bad", "Code: \"x\", Note: \"real\"", false, VerificationState.Verified)]
    [InlineData("import Hf.Lib as L", "L.Bad", "Code: \"zz\", Note: \"real\"", false, VerificationState.Failed)]
    [InlineData("import Hf.Lib as L", "L.Bad", "Code: \"x\", Note: \"zz\"", false, VerificationState.Failed)]
    [InlineData("import Hf.Lib", "Lib.Bad", "Code: \"zz\", Note: \"real\"", false, VerificationState.Failed)]
    [InlineData("import Hf.Lib", "Hf.Lib.Bad", "Code: \"x\", Note: \"zz\"", false, VerificationState.Failed)]
    [InlineData("import Hf.Lib", "Bad", "Code: \"zz\", Note: \"real\"", false, VerificationState.Failed)]
    [InlineData("import Hf.Lib as L", "L.Bad", "Code: \"x\", Note: \"real\"", true, VerificationState.Verified)]
    [InlineData("import Hf.Lib as L", "L.Bad", "Code: \"x\", Note: \"zz\"", true, VerificationState.Failed)]
    public void AnImportedRejectionPayload_IsCheckedFieldByField_InBothExecutors(
        string import, string error, string payload, bool check, VerificationState expected)
    {
        var rejection = check
            ? $"  check code != \"x\" rejects {error}.Pair {{ Code: code, Note: \"real\" }}\n{{"
            : $"{{\n  if (code == \"x\") {{\n    reject {error}.Pair {{ Code: code, Note: \"real\" }}\n  }}";
        const string library = """
            module Hf.Lib

            error Bad {
              Pair(Code: String, Note: String)
            }
            """;
        var app = $$"""
            module Hf.App

            {{import}}

            pure Check(code: String): Integer
              rejects {{error}}.Pair
            {{rejection}}
              return 1

              verify "imported" {
                ("x") rejects {{error}}.Pair { {{payload}} }
                ("y") == 1
              }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(app)]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var modules = analysis.Modules.ToList();
        var paths = modules.Select(m => m.Name + ".trulic").ToArray();
        var emitted = ExecutionStage.Run(modules, paths, null, VerificationPipeline.BuildReferences(), null, default);
        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(
            [(1, expected), (2, VerificationState.Verified)],
            emitted.Results.OrderBy(row => row.Line).Select((row, i) => (i + 1, row.State)));
        var evaluator = CoreEvaluator.Build(modules, paths, config: null);
        var comparison = CoreEvaluatorParity.Compare(emitted.Results, emitted.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 2 && comparison.Mismatches.Count == 0, comparison.Report);
    }

    /// <summary>A type named <c>Variants</c> keeps its own reading, and an enum's holder stays an undefined name.</summary>
    [Fact]
    public void AVariantsThatTheAuthorNames_KeepsItsReading()
    {
        var library = Library + "\n\ntype Variants: Fig\n";
        Assert.Empty(Analyze(library, App(
            "import Hf.Lib as L { Fig, Variants, Make }",
            "return match Make(n) {\n    L.Variants.Circle(r) => r\n    Fig.Square(s) => s\n  }",
            "(1) == 1")));

        var enumApp = App(
            "import Hf.Lib as L { Make }\n\nenum Color {\n  Red\n}",
            "return Color.Variants.Red == Color.Red ? 1 : 0",
            "(1) == 1");
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, Assert.Single(Analyze(Library, enumApp)).Code);
    }

    /// <summary>Beside a local <c>Fig</c>, an alias reaches the library's <c>Fig</c>: bare <c>Fig</c> and its cases
    /// stay local, the two types stay apart, and both run.</summary>
    [Fact]
    public void AnAlias_ReachesATypeThatALocalDeclarationShadows()
    {
        const string body = """
            let theirs = n > 0 ? L.Make(n) : L.Fig.Square { S: 7 }
              let mine = n > 0 ? Square(n) : Dot
              let fromMine = match mine {
                Square(s) => s
                Dot => 0
              }
              return match theirs {
                L.Fig.Circle(r) => r + fromMine
                L.Fig.Square { S: s } => s
              }
            """;
        const string local = "\n\nunion Fig {\n  Square(S: Integer)\n  Dot\n}";
        AssertRuns(Library, App("import Hf.Lib as L { Fig, Make }" + local, body, "(2) == 4\n    (-1) == 7"));

        var mixed = Assert.Single(Analyze(Library, App(
            "import Hf.Lib as L { Fig, Make }" + local, "let f: Fig = L.Make(n)\n  return 1", "(1) == 1")));
        Assert.StartsWith("A value of type `Hf.Lib.Fig` cannot fill the `Hf.App.Fig` slot", mixed.Message, StringComparison.Ordinal);

        var unaliased = Assert.Single(Analyze(Library, App("import Hf.Lib { Fig, Make }" + local, "return 1", "(1) == 1")));
        Assert.Equal(
            (DiagnosticCodes.DuplicateDeclaration, "Imported type 'Fig' conflicts with an existing declaration"),
            (unaliased.Code, unaliased.Message));
    }

    private static string Guarded(string imports, string clause, string check, string row, string body) => $$"""
        module Hf.App

        {{imports}}

        pure Guard(n: Integer): Integer
          rejects {{clause}}.MathError
          check n != 0 rejects {{check}}.MathError.Bad(n)
        {
          if (n < 0) { reject {{body}}.MathError.Bad(n) }
          return n

          verify "guard" {
            (1) == 1
            (0) rejects {{row}}.MathError.Bad(0)
          }
        }
        """;

    /// <summary>A rejection names its owner through the same spellings: the clause, the check, the row and a
    /// <c>reject</c> each refuse the replaced segment once, and the fix writes the alias.</summary>
    [Theory]
    [InlineData("Lib", "L", "L", "L", "TRULIC2001 (6,11)", "Lib.MathError")]
    [InlineData("L", "Lib", "L", "L", "TRULIC2001 (7,24)", "Lib.MathError.Bad")]
    [InlineData("L", "L", "Lib", "L", "TRULIC2001 (14,17)", "Lib.MathError.Bad")]
    [InlineData("L", "L", "L", "Lib", "TRULIC2002 (9,23)", "Lib.MathError.Bad")]
    public void ARejectionOwner_ThroughAReplacedSegment_IsRefused_AndTheFixWritesTheAlias(
        string clause, string check, string row, string body, string at, string written)
    {
        var app = Guarded("import Hf.Lib as L", clause, check, row, body);

        Assert.Equal(
            [$"{at} Qualified name '{written}' is not defined: `import Hf.Lib as L` names the module `L`, not `Lib`"],
            Errors(Library, app));

        var fixedApp = Guarded("import Hf.Lib as L", "L", "L", "L", "L");
        var rewritten = QualifierSpellingRewriter.Rewrite([Library, app])[1];
        Assert.Equal((fixedApp, 1), (rewritten.Output, rewritten.Applied));
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([Library, fixedApp])[1].Applied);
        AssertRuns(Library, fixedApp);
    }

    /// <summary>A rejection owner that the import list leaves out is refused once, in each position, with the fix
    /// that lists it in the import whose qualifier is written.</summary>
    [Theory]
    [InlineData("L", "K", "K", "K", "TRULIC2001 (7,11)", "L.MathError")]
    [InlineData("K", "L", "K", "K", "TRULIC2001 (8,24)", "L.MathError.Bad")]
    [InlineData("K", "K", "L", "K", "TRULIC2001 (15,17)", "L.MathError.Bad")]
    [InlineData("K", "K", "K", "L", "TRULIC2002 (10,23)", "L.MathError.Bad")]
    public void ARejectionOwner_ThatTheListLeavesOut_IsRefused_AndTheFixListsIt(
        string clause, string check, string row, string body, string at, string written)
    {
        const string imports = "import Hf.Lib as L { Make }\nimport Hf.Lib as K { MathError }";
        var app = Guarded(imports, clause, check, row, body);

        var refusal = Assert.Single(Analyze(Library, app));
        Assert.Equal(
            ($"{at} Qualified name '{written}' is not defined: the import list of `import Hf.Lib as L {{ Make }}` leaves out `MathError`",
                "Hf.Lib", "MathError", "L"),
            ($"{refusal.Code} ({refusal.Location.Line},{refusal.Location.Column}) {refusal.Message}",
                refusal.MissingImport?.Module, refusal.MissingImport?.Name, refusal.MissingImport?.Qualifier));

        var fixedApp = Guarded(imports.Replace("{ Make }", "{ Make, MathError }", StringComparison.Ordinal), clause, check, row, body);
        Assert.Equal(fixedApp, MissingImportRewriter.Rewrite([Library, app])[1].Output);
        AssertRuns(Library, fixedApp);
    }

    /// <summary>A transition's <c>otherwise rejects</c> refuses a replaced segment once.</summary>
    [Fact]
    public void ATransitionRejection_ThroughAReplacedSegment_IsRefusedOnce()
    {
        const string app = """
            module Hf.App

            import Hf.Lib as L

            union Job {
              Open
              Done

              transitions {
                Close(attempts: Integer) {
                  Open => Done when attempts < 3
                  otherwise rejects Lib.MathError.Bad(attempts)
                }
              }
            }
            """;
        Assert.Equal(
            [Replaced("(12,25) Qualified name 'Lib.MathError.Bad' is not defined")],
            Errors(Library, app));
        Assert.Equal(1, QualifierSpellingRewriter.Rewrite([Library, app])[1].Applied);
    }

    /// <summary>A function named like the replaced segment cannot head a dotted name, so the segment stays refused.</summary>
    [Fact]
    public void AFunctionNamedLikeAReplacedSegment_LeavesItRefused()
    {
        var app = App("import Hf.Lib as L", "return Lib.Make(n) == L.Make(n) ? Lib(n) : 0", "(1) == 1")
            + "\n\npure Lib(n: Integer): Integer\n{\n  return n\n\n  verify \"l\" {\n    (1) == 1\n  }\n}\n";
        Assert.Equal([Replaced("(7,10) Qualified name 'Lib.Make' is not defined")], Errors(Library, app));
        Assert.Equal(1, QualifierSpellingRewriter.Rewrite([Library, app])[1].Applied);
    }

    /// <summary>A replaced segment that an imported type also spells keeps naming that type.</summary>
    [Fact]
    public void AnImportedTypeNamedLikeAReplacedSegment_KeepsItsReading()
    {
        const string other = """
            module Hf.Other

            union Lib {
              Box(W: Integer)
              Empty
            }
            """;
        const string app = """
            module Hf.App

            import Hf.Lib as L { Make }
            import Hf.Other { Lib }

            pure Pick(n: Integer): Lib
            {
              return n == 0 ? Lib.Empty : Lib.Box(n)

              verify "p" {
                (1) == Lib.Box(1)
                (0) == Lib.Empty
              }
            }
            """;
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([Library, other, app])[2].Applied);
        AssertRuns(Library, other, app);
    }

    /// <summary>Only an arm of the handling form may name a kind of the callee's error through a list that leaves the
    /// error out; a match over an error value may not.</summary>
    [Fact]
    public void AMatchOverAnErrorValue_ReachesNoLeftOutError()
    {
        var handled = App(
            "import Hf.Lib as L { Risky }",
            "return match L.Risky(n) {\n    L.MathError.Bad(w) => w\n    v => v\n  }",
            "(1) == 1\n    (0) == 0");
        AssertRuns(Library, handled);

        var valued = App(
            "import Hf.Lib as L { Pick }",
            "return match L.Pick(n) {\n    L.MathError.Bad(w) => w\n  }",
            "(1) == 1");
        var refusal = Assert.Single(Analyze(Library, valued));
        Assert.Equal(
            (DiagnosticCodes.UndefinedSymbol, 8, 5, "L"),
            (refusal.Code, refusal.Location.Line, refusal.Location.Column, refusal.MissingImport?.Qualifier));
    }

    /// <summary>A private type keeps its own refusal, and no fix lists it.</summary>
    [Fact]
    public void APrivateType_KeepsItsOwnRefusal()
    {
        var app = App("import Hf.Lib as L { Make }", "return L.Secret { K: n } == L.Secret { K: 1 } ? 1 : 0", "(1) == 1");
        Assert.Equal(
            [
                "TRULIC2176 (7,10) 'Secret' is private to module 'Hf.Lib': another module cannot use it",
                "TRULIC2176 (7,31) 'Secret' is private to module 'Hf.Lib': another module cannot use it",
            ],
            Errors(Library, app));
        Assert.All(Analyze(Library, app), refusal => Assert.Null(refusal.MissingImport));
        Assert.Equal(0, MissingImportRewriter.Rewrite([Library, app])[1].Applied);
    }

    /// <summary>A construction through a replaced segment is refused once.</summary>
    [Fact]
    public void AConstruction_ThroughAReplacedSegment_IsRefusedOnce()
    {
        var app = App("import Hf.Lib as L", "return Lib.Box { W: n } == L.Box { W: 1 } ? 1 : 0", "(1) == 1");
        Assert.Equal(
            [Replaced("(7,10) Qualified name 'Lib.Box' is not defined")],
            Errors(Library, app));
        AssertRuns(Library, QualifierSpellingRewriter.Rewrite([Library, app])[1].Output);
    }

    /// <summary>A handling arm reads a check rejection after the type that declares it, never through
    /// <c>Variants</c>.</summary>
    [Fact]
    public void AHandlingArm_ReadsNoCheckRejectionThroughVariants()
    {
        const string module = """
            module Hf.Codes

            type Code: Integer
              check value > 0 rejects Low("low")

            type MyCode: Code

            pure Parse(n: Integer): Code
              rejects Code.Low
            {
              return Code(n)

              verify "p" {
                (1) == Code(1)
                (0) rejects Code.Low
              }
            }

            pure Host(n: Integer): Integer
            {
              return match Parse(n) {
                MyCode.Variants.Low => 0
                c => c.Value
              }

              verify "h" {
                (1) == 1
                (0) == 0
              }
            }
            """;
        Assert.Equal(
            ["TRULIC2209 (22,5) `MyCode.Variants.Low` reads the case through `Variants`, which only the generated C# declares; write `MyCode.Low`"],
            Errors(module));
        var rewritten = QualifierSpellingRewriter.Rewrite([module])[0];
        Assert.Equal((module.Replace("MyCode.Variants.Low", "MyCode.Low", StringComparison.Ordinal), 1), (rewritten.Output, rewritten.Applied));
        AssertRuns(rewritten.Output);
    }
}
