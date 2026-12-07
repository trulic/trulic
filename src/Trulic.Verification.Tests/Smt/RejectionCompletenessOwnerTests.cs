using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Rejection completeness (ADR-0010) owes every declared member of a whole
/// error a <c>rejects</c> clause names, whichever module declares the error
/// and however the clause spells it: <c>rejects E</c> over an imported
/// <c>E</c>, <c>rejects L.E</c> behind a module qualifier, and
/// <c>rejects P.An.E</c> under the module's own name (language reference,
/// "Qualified names", §4.2). A construction and a witnessing row count for
/// the member by its declaring identity.
/// </summary>
public class RejectionCompletenessOwnerTests
{
    private const string Library = """
        module P.Lib

        error E { Low, Dead }
        """;

    /// <summary>A rejection the body raises owes a row (TRULIC3002), so
    /// <c>Dead</c> has one; no row runs here.</summary>
    private static string ImportedProgram(string import, string owner) => $$"""
        module P.An

        {{import}}

        pure F(n: Integer): Integer
          rejects {{owner}}
          check n >= 0 rejects {{owner}}.Low
          verify "f" {
            (1) == 1
            (-1) rejects {{owner}}.Low
            (0) rejects {{owner}}.Dead
          }
        {
          if (n > 0 && n < 0) {
            reject {{owner}}.Dead;
          }
          return n;
        }
        """;

    /// <summary>The fixture is a program `trulic compile` analyses clean, as
    /// production requires before it generates a VC.</summary>
    private static List<ModuleDecl> Clean(params string[] sources)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source)).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture does not analyse clean:\n" + string.Join("\n", errors));
        return modules;
    }

    private static List<(string Entry, VerificationState State, VerificationFailureReason? Reason, int Line, int Column, string? Message)>
        Completeness(IReadOnlyList<ModuleDecl> modules, IReadOnlySet<string>? witnesses = null) =>
        ModuleVcGenerator.Run(modules, [.. modules.Select(m => m.Name + ".trulic")], witnessedVariants: witnesses)
            .Results
            .Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness)
            .Select(r => (r.EntryName, r.State, r.Reason, r.Line, r.Column, r.Message))
            .ToList();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACallDoesNotHandOnItsCalleesHostEntryRejection(bool imported)
    {
        const string library = """
            module Test.AliasLibrary

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure Read(p: Positive): Integer
              rejects E
              verify "read" { (1) == 1 }
            {
              return p;
            }
            """;
        const string forward = """
            pure Forward(p: Positive): Integer
              rejects E
              verify "forward" { (1) == 1 }
            {
              return Read(p);
            }

            pure ForwardAgain(p: Positive): Integer
              rejects E
              verify "forward again" { (1) == 1 }
            {
              return Forward(p);
            }
            """;
        var modules = imported
            ? Clean(library, "module Test.Consumer\n\nimport Test.AliasLibrary\n\n" + forward)
            : Clean(library + "\n\n" + forward);

        Assert.Empty(Completeness(modules));
    }

    [Fact]
    public void AReturnedErrorValueDoesNotTurnAHostEntryRejectionIntoABodyRejection()
    {
        var modules = Clean("""
            module Test.ReturnedErrorValue

            error E { Bad }

            type Positive: Integer
              check value > 0 rejects E.Bad
              verify "boundary" {
                (0) rejects E.Bad
                (1) == 1
              }

            pure Read(p: Positive): E
              rejects E
              verify "read" { (1) == E.Bad }
            {
              return E.Bad;
            }
            """);

        Assert.Empty(Completeness(modules));
    }

    [Theory]
    [InlineData("TooHigh", 24)]
    [InlineData("NotPositive", 11)]
    public void AWholeError_OwesBodyRejectionsIncludingKindsTheHostEntryCanReturn(string bodyKind, int column)
    {
        var variants = bodyKind == "TooHigh" ? "NotPositive, TooHigh" : "NotPositive";
        var modules = Clean($$"""
            module Test.AliasEntry

            error E { {{variants}} }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure Read(q: Positive, n: Integer): Integer
              rejects E
              check n < 10 rejects E.{{bodyKind}}
              verify "read" {
                (1, 0) == 1
                (1, 10) rejects E.{{bodyKind}}
              }
            {
              return q;
            }
            """);

        Assert.Equal(
            [($"vc.reject.Read.{bodyKind}", VerificationState.Verified, null, 3, column,
                $"rejection variant `{bodyKind}` is producible: its reject path condition is satisfiable (symbolic)")],
            Completeness(modules));
    }

    [Theory]
    [InlineData("import P.Lib", "E")]
    [InlineData("import P.Lib as L", "L.E")]
    [InlineData("import P.Lib as L", "Lib.E")]
    [InlineData("import P.Lib as L", "P.Lib.E")]
    public void AnImportedWholeError_OwesEachMember_AndTheMemberBehindAnUnsatisfiableGuardFails(string import, string owner)
    {
        var modules = Clean(Library, ImportedProgram(import, owner));

        // The clause stands on line 6 of the program, after `rejects `.
        Assert.Equal(
            [
                ("vc.reject.F.Low", VerificationState.Verified, null, 6, 11,
                    "rejection variant `Low` is producible: its reject path condition is satisfiable (symbolic)"),
                ("vc.reject.F.Dead", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, 6, 11,
                    "declared rejection variant `Dead` is never produced by `F` (its guard is unsatisfiable — a dead contract member)"),
            ],
            Completeness(modules));
    }

    [Fact]
    public void ARowThatPasses_WitnessesTheImportedMember_ByItsDeclaringIdentity()
    {
        var modules = Clean(Library, ImportedProgram("import P.Lib as L", "L.E"));
        var fn = modules[1].Declarations.OfType<FunctionDecl>().Single();
        var block = fn.VerifyBlocks.Single();
        var row = new VerificationResult(
            EntryName: VerifyEntryNaming.EntryName(fn.Name, block.Name, 1, block.Assertions.Count),
            SourceFile: "P.An.trulic", Line: 1, Column: 1,
            State: VerificationState.Verified, TargetFunction: "P.An.F");

        var witnesses = RejectionWitnessIndex.Build(modules, [row]);

        Assert.Equal(["P.An.F::P.Lib.E.Low"], witnesses);
        Assert.Equal(
            ("vc.reject.F.Low", VerificationState.Verified, (VerificationFailureReason?)null, 6, 11,
                "rejection variant `Low` is producible: witnessed by a passing verify row"),
            Completeness(modules, witnesses)[0]);
    }

    /// <summary>The module's own name in front of a local error is the error
    /// itself: the same obligations, at the same members, with the same
    /// verdicts.</summary>
    [Fact]
    public void ALocalWholeErrorUnderTheModulesOwnName_OwesWhatTheBareSpellingOwes()
    {
        static string Program(string owner) => $$"""
            module P.An

            error E2 { Low, High }

            pure F(n: Integer): Integer
              rejects {{owner}}
              check n > 0 rejects E2.Low
              verify "f" {
                (1) == 1
                (0) rejects E2.Low
              }
            {
              return n;
            }
            """;

        static List<ModuleDecl> WithDeadMember(string source)
        {
            var module = TrulicParser.Parse(source);
            var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(DiagnosticCodes.DeadContractMember, Assert.Single(errors).Code);
            return [module];
        }

        var bare = Completeness(WithDeadMember(Program("E2")));
        var qualified = Completeness(WithDeadMember(Program("P.An.E2")));

        Assert.Equal(
            [
                ("vc.reject.F.Low", VerificationState.Verified, null, 3, 12,
                    "rejection variant `Low` is producible: its reject path condition is satisfiable (symbolic)"),
                ("vc.reject.F.High", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, 3, 17,
                    "declared rejection variant `High` is never produced by `F` (no construction site)"),
            ],
            bare);
        Assert.Equal(bare, qualified);
    }

    /// <summary>Two owners in one clause can each declare a member of the
    /// same name. Only those results take the declaring identity into their
    /// name, so the module alias and the module order do not decide it, and a
    /// witness still finds its result.</summary>
    [Theory]
    [InlineData("L", false)]
    [InlineData("M", true)]
    public void ResultsThatShareAName_TakeTheirDeclaringOwner(string alias, bool libraryFirst)
    {
        const string library = """
            module P.Lib

            error E { Low }
            """;
        var owner = $"{alias}.E";
        var app = $$"""
            module P.App

            import P.Lib as {{alias}}

            error E2 { Low, High }

            pure F(n: Integer): Integer
              rejects E2 | {{owner}}
              check n >= 0 rejects E2.Low
              check n < 100 rejects E2.High
              check n > 0 rejects {{owner}}.Low
              verify "f" {
                (1) == 1
                (-1) rejects E2.Low
                (100) rejects E2.High
                (0) rejects {{owner}}.Low
              }
            {
              return n;
            }

            pure C(n: Integer): Integer
              rejects {{owner}}
              check n > 0 rejects {{owner}}.Low
              verify "c" {
                (1) == 1
                (0) rejects {{owner}}.Low
              }
            {
              return n;
            }
            """;
        var modules = libraryFirst ? Clean(library, app) : Clean(app, library);
        static string Symbolic(string variant) =>
            $"rejection variant `{variant}` is producible: its reject path condition is satisfiable (symbolic)";

        var results = Completeness(modules);

        Assert.Equal(
            [
                ("vc.reject.F.P.App.E2.Low", VerificationState.Verified, null, 5, 12, Symbolic("Low")),
                ("vc.reject.F.High", VerificationState.Verified, null, 5, 17, Symbolic("High")),
                ("vc.reject.F.P.Lib.E.Low", VerificationState.Verified, null, 8, 16, Symbolic("Low")),
                ("vc.reject.C.Low", VerificationState.Verified, null, 23, 11, Symbolic("Low")),
            ],
            results);
        Assert.Equal(
            results.Select(r => r.Entry),
            ModuleVcGenerator.CollectSubjects(modules, [.. modules.Select(m => m.Name + ".trulic")])
                .Where(s => s.Claim == ModuleVcClaim.RejectionCompleteness)
                .Select(s => s.EntryName));
        var witnessed = Completeness(modules, new HashSet<string> { "P.App.F::P.Lib.E.Low" })
            .Where(r => r.Message!.Contains("witnessed", System.StringComparison.Ordinal))
            .Select(r => r.Entry);
        Assert.Equal(["vc.reject.F.P.Lib.E.Low"], witnessed);
    }

    /// <summary>A clause that names one owner twice owes its members twice,
    /// as before. A name only that owner declares keeps its short form.</summary>
    [Fact]
    public void AnOwnerNamedTwice_KeepsItsNames_BesideAnotherOwner()
    {
        var modules = Clean(
            """
            module P.Lib

            error E { Low }
            """,
            """
            module P.App

            import P.Lib as L

            error E2 { Low, High }

            pure F(n: Integer): Integer
              rejects E2 | P.App.E2 | L.E
              check n >= 0 rejects E2.Low
              check n < 100 rejects E2.High
              check n > 0 rejects L.E.Low
              verify "f" {
                (1) == 1
                (-1) rejects E2.Low
                (100) rejects E2.High
                (0) rejects L.E.Low
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            [
                "vc.reject.F.P.App.E2.Low", "vc.reject.F.High",
                "vc.reject.F.P.App.E2.Low", "vc.reject.F.High",
                "vc.reject.F.P.Lib.E.Low",
            ],
            Completeness(modules).Select(r => r.Entry));
    }

    private static List<ModuleDecl> HandingOn(string owner, string local = "", string body = "return C(n);")
    {
        var head = owner == "E" ? "error E { Low }" : "import P.Lib as L";
        return Clean(
            """
            module P.Lib

            error E { Low }
            """,
            $$"""
            module P.An

            {{head}}

            pure C(n: Integer): Integer
              rejects {{owner}}
              check n > 0 rejects {{owner}}.Low
              verify "c" {
                (1) == 1
                (0) rejects {{owner}}.Low
              }
            {
              return n;
            }

            pure F(n: Integer): Integer
              rejects {{owner}}
              {{local}}
              verify "f" {
                (1) == 1
                {{(local == "" ? "" : "(10) rejects E.Low")}}
              }
            {
              {{body}}
            }
            """);
    }

    private static (VerificationState, VerificationFailureReason?, string?) LowOfF(
        IReadOnlyList<ModuleDecl> modules, IReadOnlySet<string>? witnesses = null) =>
        Completeness(modules, witnesses).Where(r => r.Entry == "vc.reject.F.Low")
            .Select(r => (r.State, r.Reason, r.Message)).Single();

    [Theory]
    [InlineData("E", "P.An.E.Low")]
    [InlineData("L.E", "P.Lib.E.Low")]
    public void AHandedOnRejection_AsksForTheCallersOwnRow_AndOnlyThatRowWitnessesIt(string owner, string identity)
    {
        var modules = HandingOn(owner);
        var asked = (VerificationState.Failed, (VerificationFailureReason?)VerificationFailureReason.RejectionVariantDead,
            $"declared rejection variant `Low` has no construction site in `F`, and no passing verify row of `F` rejects `{owner}.Low`; a function `F` calls declares it");

        Assert.Equal(asked, LowOfF(modules));
        Assert.Equal(asked, LowOfF(modules, new HashSet<string> { $"P.An.C::{identity}" }));
        Assert.Equal(
            (VerificationState.Verified, (VerificationFailureReason?)null,
                "rejection variant `Low` is producible: witnessed by a passing verify row"),
            LowOfF(modules, new HashSet<string> { $"P.An.F::{identity}" }));
    }

    /// <summary>A call proves no reach, so an argument the callee never
    /// rejects still leaves only the row to ask for, and the result states
    /// only what the source shows. A call no execution reaches by the
    /// literal rules hands nothing on: a branch a literal
    /// condition never takes, or code after an exit.</summary>
    [Theory]
    [InlineData("return C(1);", true)]
    [InlineData("if (false) { return C(n); } return n;", false)]
    [InlineData("if (true) { return n; } else { return C(n); }", false)]
    [InlineData("return n; return C(n);", false)]
    [InlineData("if (true) { return n; } return C(n);", false)]
    [InlineData("if (true) { n; } return C(n);", false)]
    [InlineData("if (false) { return n; } else { n; } return C(n);", false)]
    [InlineData("if (n > 0) { n; } else { 0; } return C(n);", false)]
    [InlineData("if (n > 0) { if (true) { return n; } } else { return 0; } return C(n);", false)]
    [InlineData("match n { 0 => { return 0; }, _ => { return n; } }; return C(n);", false)]
    [InlineData("if (n > 0) { return n; } return C(n);", true)]
    public void ACallClaimsNoReach_AndACallNoInputReachesHandsNothingOn(string body, bool handedOn)
    {
        var message = handedOn
            ? "declared rejection variant `Low` has no construction site in `F`, and no passing verify row of `F` rejects `E.Low`; a function `F` calls declares it"
            : "declared rejection variant `Low` is never produced by `F` (no construction site)";
        Assert.Equal((VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, message),
            LowOfF(HandingOn("E", body: body)));
    }

    /// <summary>A literal-true check never rejects, so the call in its head
    /// hands nothing on.</summary>
    [Fact]
    public void ACallInALiteralTrueCheck_HandsNothingOn()
    {
        var modules = Clean("""
            module P.An

            error E { Low, Other }

            pure C(n: Integer): E
              rejects E.Low
              check n > 0 rejects E.Low
              verify "c" {
                (1) == E.Other
                (0) rejects E.Low
              }
            {
              return E.Other;
            }

            pure F(n: Integer): Integer
              rejects E
              check true rejects C(n)
              verify "f" {
                (1) == 1
                (0) rejects E.Other
                (-1) rejects E.Low
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            [
                ("vc.reject.F.Low", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, 3, 11,
                    "declared rejection variant `Low` is never produced by `F` (no construction site)"),
                ("vc.reject.F.Other", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, 3, 16,
                    "declared rejection variant `Other` is never produced by `F` (no construction site)"),
            ],
            Completeness(modules));
    }

    /// <summary>A site of <c>F</c>'s own, which owes its row (TRULIC3002),
    /// keeps the verdict the solver gives it, whatever its call hands
    /// on.</summary>
    [Theory]
    [InlineData("check n < 10 rejects E.Low", VerificationState.Verified, null,
        "rejection variant `Low` is producible: its reject path condition is satisfiable (symbolic)")]
    [InlineData("check n > 0 || n < 1 rejects E.Low", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead,
        "declared rejection variant `Low` is never produced by `F` (its guard is unsatisfiable — a dead contract member)")]
    public void ALocalSiteBesideAHandedOnRejection_KeepsItsSymbolicVerdict(
        string check, VerificationState state, VerificationFailureReason? reason, string message)
    {
        Assert.Equal((state, reason, message), LowOfF(HandingOn("E", check)));
    }

    /// <summary>A callee's kind that only its host-entry alias check returns
    /// is not handed on: a caller that never passes an unchecked value has
    /// no producer of it (TRULIC3003), and its result stays the dead
    /// one.</summary>
    [Fact]
    public void ACalleesHostEntryOnlyRejection_IsNotHandedOnToItsCaller()
    {
        var module = TrulicParser.Parse("""
            module Test.HostEntryOnly

            error E { NotPositive }

            type Positive: Integer
              check value > 0 rejects E.NotPositive
              verify "boundary" {
                (0) rejects E.NotPositive
                (1) == 1
              }

            pure One(): Positive
              verify "one" { () == 1 }
            {
              return 1;
            }

            pure Read(p: Positive): Integer
              rejects E
              verify "read" { (1) == 1 }
            {
              return p;
            }

            pure F(n: Integer): Integer
              rejects E
              verify "f" { (1) == 1 }
            {
              return Read(One()) + n;
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeadContractMember, Assert.Single(errors).Code);

        Assert.Equal(
            [("vc.reject.F.NotPositive", VerificationState.Failed, VerificationFailureReason.RejectionVariantDead, 3, 11,
                "declared rejection variant `NotPositive` is never produced by `F` (no construction site)")],
            Completeness([module]));
    }
}
