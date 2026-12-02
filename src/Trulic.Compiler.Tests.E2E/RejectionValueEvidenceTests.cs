using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The fixture populations are hand-kept, not derived.
/// A new language form or route is not crossed until a case names it; exact counts
/// describe these fixtures rather than completeness of the language.</summary>
public sealed partial class RejectionValueEvidenceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-value-evidence-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    public static readonly string[] Forms = ["check", "check-ufcs", "body", "body-ufcs", "stored"];

    private static string[] Advice(string form) => form is "body" or "body-ufcs"
        ? [$"TRULIC6001:this `if`-reject can be expressed as a precondition: `check n == 1 rejects {(form == "body" ? "Mk(n)" : "n.Mk()")}`"] : [];

    internal static string Source(string form, bool multi, bool complete, bool privateFunction = false) =>
        "module Test.Values\nerror E { Bad, Worse }\n"
        + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad\n(8) == E.Worse }\n{ return if (n == 7) { E.Bad } else { E.Worse }; }\n"
        + (privateFunction ? "private " : "") + "pure F(n: Integer): Integer rejects " + (multi ? "E.Bad | E.Worse" : "E") + "\n"
        + (form.StartsWith("check", StringComparison.Ordinal) ? "check n == 1 rejects " + (form == "check" ? "Mk(n)" : "n.Mk()") + "\n" : "")
        + (privateFunction ? "" : "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n" + (complete ? "(8) rejects E.Worse\n" : "") + "}\n")
        + (form.StartsWith("check", StringComparison.Ordinal) ? "{ return n; }" : "{ if (n != 1) { " + (form == "stored" ? "let e = Mk(n); reject e;" : "reject " + (form == "body" ? "Mk(n)" : "n.Mk()") + ";") + " } return n; }");

    public static IEnumerable<object[]> EvidenceCells() =>
        from form in Forms from multi in new[] { false, true } from complete in new[] { false, true }
        select new object[] { form, multi, complete };

    [Fact]
    public void EvidencePopulation() => Assert.Equal(20, EvidenceCells().Count());

    [Theory]
    [MemberData(nameof(EvidenceCells))]
    public void AValueContributesEveryKindToTheContract(string form, bool multi, bool complete)
    {
        var source = Source(form, multi, complete);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.Equal((complete ? Array.Empty<string>() : ["TRULIC3002:Rejection 'E.Worse' is used in function 'F' but has no verification"]).Concat(Advice(form)),
            diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        if (!complete) return;
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(Advice(form), run.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.Equal(5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PrivateValuesOweEvidenceFromTheirCallers(bool multi, bool caller)
    {
        var source = Source("body", multi, true, privateFunction: true);
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "F");
        Assert.Equal(new[] { "E.Bad", "E.Worse" }, ContractValidator.RejectionsRequiringEvidence(function, analysis,
            TemporalRejectionSites.Collect(module, analysis).ByNode).Select(k => k.Spelling));
        if (caller)
            source += "\npure G(n: Integer): Integer rejects E verify \"g\" { (1) == 1\n(7) rejects E.Bad\n(8) rejects E.Worse } { return F(n); }";
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.Equal(caller ? new[] { "TRULIC6001" } : new[] { "TRULIC3002", "TRULIC3002", "TRULIC3005", "TRULIC3005", "TRULIC6001" },
            run.Diagnostics.Select(d => d.Code).OrderBy(c => c, StringComparer.Ordinal));
        if (caller)
        {
            Assert.Equal(multi ? 0 : 2, run.Results.Count(r => r.State == VerificationState.Refused));
            Assert.All(run.Results, r => Assert.Equal(!multi && r.TargetFunction == "Test.Values.F"
                && r.Claim == ModuleVcClaim.RejectionCompleteness ? VerificationState.Refused : VerificationState.Verified, r.State));
        }
    }

    public static IEnumerable<object[]> AliasCells() =>
        from form in Forms from multi in new[] { false, true } from depth in new[] { 0, 1, 2 } from imported in new[] { false, true }
        select new object[] { form, multi, depth, imported };

    [Fact]
    public void AliasPopulation() => Assert.Equal(60, AliasCells().Count());

    [Theory]
    [MemberData(nameof(AliasCells))]
    public void AnErrorAliasCanEnterAChannelUnion(string form, bool multi, int depth, bool imported)
    {
        var source = Source(form, multi: false, complete: true)
            .Replace("error E { Bad, Worse }", "error E { Bad, Worse }\nerror Other { Spare }\ntype One: E\ntype Two: One", StringComparison.Ordinal)
            .Replace("Mk(n: Integer): E", "Mk(n: Integer): " + (depth == 0 ? "E" : depth == 1 ? "One" : "Two"), StringComparison.Ordinal);
        if (multi)
            source = source.Replace("rejects E\n", "rejects E | Other\ncheck n != 2 rejects Other.Spare\n", StringComparison.Ordinal)
                .Replace("verify \"f\" { (1) == 1", "verify \"f\" { (2) rejects Other.Spare\n(1) == 1", StringComparison.Ordinal);
        if (imported)
        {
            var at = source.IndexOf("pure F", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(_root, "Library.trulic"), source[..at].Replace("module Test.Values", "module Test.Library", StringComparison.Ordinal));
            source = "module Test.Values\nimport Test.Library\n" + source[at..];
        }
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var run = VerifyRunner.Run(_root);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(Advice(form), run.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.Equal(multi ? 6 : 5, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Theory]
    [InlineData("body")]
    [InlineData("check")]
    [InlineData("match")]
    public void OwnedResultLeavesBindAndExecute(string form)
    {
        const string conditional = "if (n == 2) { Code.Low } else { Code.High }";
        const string match = "match n { 2 => Code.Low, _ => Code.High }";
        var source = OwnedSource(form == "body" ? "" : $"check n == 1 rejects {(form == "match" ? match : conditional)}",
            form == "body" ? $"if (n != 1) {{ reject {conditional}; }}" : "");
        var module = TrulicParser.Parse(source);
        var analysis = ModuleAnalysis.Build(module);
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var head = Assert.Single(RejectionSites.HeadsOf(function));
        Assert.Equal(["Low", "High"], ResultFlow.Leaves(head)
            .Select(leaf => Assert.IsType<Symbol.Variant>(analysis.Typed.SymbolOf(leaf)).Name));
        var (control, type) = head switch
        {
            IfExpr conditionalHead => (conditionalHead.Condition, "Boolean"),
            MatchExpr matchHead => (matchHead.Subject, "Integer"),
            _ => throw new InvalidOperationException(),
        };
        Assert.Equal(type, analysis.Typed.TypeOf(control)?.Type.Name);
        Assert.Equal(["Code.High", "Code.Low"], ContractValidator.ObligationsOf(module, [module]).Single().Rejections);
        AssertRows(source, 6);
    }

    [Fact]
    public void ValueQualifierShadowsAnOwnedRejectionQualifier()
    {
        const string library = """
            module P.Source
            type Code: Integer check value > 0 rejects Low("too low")
              verify "code" { (1) == 1
                (0) rejects Low }
            """;
        const string source = """
            module P.Shadow
            import P.Source as Lib
            error E { Bad }
            shape Inner { Low: E }
            shape Box { Code: Inner }
            pure F(n: Integer, Lib: Box): Integer rejects E | Lib.Code.Low
              check n != 3 rejects P.Source.Code.Low
              check n == 1 rejects if (n == 2) { Lib.Code.Low } else { E.Bad }
              verify "f" { (1, Box { Code: Inner { Low: E.Bad } }) == 1
                (2, Box { Code: Inner { Low: E.Bad } }) rejects E.Bad
                (3, Box { Code: Inner { Low: E.Bad } }) rejects P.Source.Code.Low }
            { return n; }
            """;
        var module = TrulicParser.Parse(source);
        var modules = new[] { TrulicParser.Parse(library), module };
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var value = Assert.IsType<IfExpr>(function.Checks[1].RejectsExpr).ThenBranch;
        // A Pascal-case parameter exercises the precedence before the name case rule.
        var typed = ModuleAnalysis.Build(module, modules).Typed;
        Assert.Equal("E", typed.TypeOf(value)?.Type.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedCheckHeadsRespectSourceOrder(bool declaredFirst)
    {
        const string owned = "check n == 1 rejects if (n == 2) { Code.Low } else { Code.High }";
        const string declared = "check n != 9 rejects E.Bad";
        var checks = declaredFirst ? declared + "\n" + owned : owned + "\n" + declared;
        var source = OwnedSource(checks, "", mixed: true);
        var rows = RunRows(source, allowDeadCheck: !declaredFirst);
        Assert.Equal(7, rows.Length);
        var failed = rows.Where(r => r.State != VerificationState.Verified).ToArray();
        if (declaredFirst) Assert.Empty(failed);
        else
        {
            var failure = Assert.Single(failed);
            Assert.Equal(VerificationState.Failed, failure.State);
            Assert.Equal(("High", "Bad"), (failure.Actual, failure.Expected));
            var assembly = AliasLandingE2ETests.CompileAndLoad(source);
            var outcome = AliasLandingE2ETests.Outcome(AliasLandingE2ETests.CallIn(assembly, "F", 9L));
            Assert.False(outcome.IsOk);
            var actual = Assert.IsAssignableFrom<Trulic.Runtime.IRejectionUnion>(outcome.Payload).Kind.GetType();
            Assert.Equal(("P.C1a", "Code", "High"), (actual.Namespace, actual.DeclaringType?.DeclaringType?.Name, actual.Name));
        }
    }

    [Fact]
    public void HandlingArmCanRaiseItsOwnCase()
    {
        AssertRows(Narrowed, 6);
        var module = TrulicParser.Parse(Narrowed);
        Assert.Equal(["E.Bad"], ContractValidator.ObligationsOf(module, [module]).Single(o => o.Function == "F").Rejections);
    }

    [Fact]
    public void HandlingArmCannotRaiseItsCaseUnderAnotherMember()
    {
        var source = Narrowed.ReplaceLineEndings("\n")
            .Replace("rejects E.Bad\n  verify", "rejects E.Worse\n  verify", StringComparison.Ordinal)
            .Replace("(2) rejects E.Bad\n    (3) == 0", "(2) rejects E.Worse\n    (3) == 0", StringComparison.Ordinal);
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(new[]
        {
            ("TRULIC3004", 20, 29, "Rejection value of 'E.Bad' is not carried by 'rejects E.Worse' in function 'F'"),
            ("TRULIC3003", 13, 1, "Rejection 'E.Worse' is declared in `rejects E.Worse` but never used in function 'F'"),
        }, diagnostics.Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message)));
    }

    [Fact]
    public void ComputedIfCountsBothDeclaredKinds()
    {
        const string source = """
            module P.S27
            error E { A, B }
            pure F(n: Integer): Integer rejects E
              verify "f" { (1) == 1
                (2) rejects E.A
                (3) rejects E.B }
            {
              if (n != 1) { reject if (n == 2) { E.A } else { E.B }; }
              return n;
            }
            """;
        AssertRows(source, 3);
        var module = TrulicParser.Parse(source);
        Assert.Equal(["E.A", "E.B"], ContractValidator.ObligationsOf(module, [module]).Single().Rejections);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FoldCountsItsAccumulatorError(bool witnessed)
    {
        var source = """
            module P.S27
            error E { Bad }
            pure F(xs: List<Integer>): Integer
              rejects E
              verify "f" { ([]) == 0
                ([1]) rejects E.Bad }
            {
              if (xs.Length > 0) { reject xs.fold(E.Bad, acc => x => acc); }
              return 0;
            }
            """;
        if (witnessed) AssertRows(source, 2);
        else source = source.Replace("    ([1]) rejects E.Bad }", "  }", StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var obligations = ContractValidator.ObligationsOf(module, [module]).Single();
        Assert.Equal(["Bad"], obligations.Rejections);
        Assert.Equal(witnessed ? [] : ["Bad"], obligations.Missing);
        var diagnostics = analysis.Diagnostics.Where(d => d.Code is "TRULIC3002" or "TRULIC3003").ToArray();
        if (witnessed) Assert.Empty(diagnostics);
        else
        {
            var missing = Assert.Single(diagnostics);
            Assert.Equal(("TRULIC3002", 3, 1, "Rejection 'Bad' is used in function 'F' but has no verification"),
                (missing.Code, missing.Location.Line, missing.Location.Column, missing.Message));
        }
    }

    private const string Narrowed = """
        module P.S36
        error E { Bad, Worse }
        pure G(n: Integer): Integer
          rejects E
          verify "g" { (1) == 1
            (2) rejects E.Bad
            (3) rejects E.Worse }
        {
          if (n == 2) { reject E.Bad; }
          if (n == 3) { reject E.Worse; }
          return n;
        }
        pure F(n: Integer): Integer
          rejects E.Bad
          verify "f" { (1) == 1
            (2) rejects E.Bad
            (3) == 0 }
        {
          match G(n) {
            Bad failure => { reject failure; }
            Worse => { return 0; }
            v => { return v; }
          };
        }
        """;

    [Theory]
    [InlineData(false, "TRULIC6001")]
    [InlineData(true, "TRULIC6002")]
    public void LegalGuardExecutesBeforeAndAfterConversion(bool hoistLet, string code)
    {
        var source = $$"""
            module P.Main
            error E { Bad }
            pure F(n: Integer): Integer rejects E
              verify "f" { (1) == 1
                (2) rejects E.Bad }
            {
              {{(hoistLet ? "let rejected = n == 2;\n  if (rejected)" : "if (n == 2)")}} { reject E.Bad; }
              return n;
            }
            """;
        var module = TrulicParser.Parse(source);
        Assert.Equal(code, Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics).Code);
        var unrelated = TrulicParser.Parse(source + "\npure Broken(): Integer { return missing; }");
        Assert.Equal(code, Assert.Single(IfRejectPreconditionAnalyzer.Collect(unrelated)).Diagnostic.Code);
        var rewrite = IfRejectRewriter.Rewrite(source);
        Assert.Equal(1, rewrite.Applied);
        AssertRows(source, 2);
        AssertRows(Assert.IsType<string>(rewrite.Output), 2);
    }

    [Theory]
    [InlineData("\"empty\"", "empty")]
    [InlineData("value + \"!\"", "!")]
    public void AliasCheckCanSupplyAStringMessage(string head, string expected)
    {
        var source = $$"""
            module P.Messages
            type Code: String
              check value != "" rejects {{head}}
              verify "c" { ("b") == "b" }
            """;
        var assembly = AliasLandingE2ETests.CompileAndLoad(source);
        var create = assembly.GetType("P.Messages.Code", throwOnError: true)!.GetMethod("Create")!;
        Assert.True(AliasLandingE2ETests.Outcome(create.Invoke(null, ["b"])).IsOk);
        var rejected = AliasLandingE2ETests.Outcome(create.Invoke(null, [""]));
        Assert.False(rejected.IsOk);
        Assert.Equal(expected, rejected.Payload);
    }

    private static string OwnedSource(string checks, string body, bool mixed = false) => $$"""
        module P.C1a
        error E { Bad }
        type Code: Integer
          check value > 0 rejects Low("too low")
          check value < 100 rejects High("too high")
          verify "c" { (1) == 1
            (0) rejects Low
            (100) rejects High }
        pure F(n: Integer): Integer rejects {{(mixed ? "E | " : "")}}Code.Low | Code.High
        {{checks}}
          verify "f" { (1) == 1
            (2) rejects Code.Low
            (3) rejects Code.High{{(mixed ? "\n    (9) rejects E.Bad" : "")}} }
        {
          {{body}}
          return n;
        }
        """;

    [Fact]
    public void ARejectingTemporalCallInACheckPredicate_ReportsThePreconditionDiagnostic()
    {
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), """
            module Test.CheckPredicate

            error Fault { Invalid }

            pure Inspect(day: Date, span: CalendarDuration, limit: Date): Date
              rejects Fault | CalendarShiftFault
              check day.plus(span) <= limit rejects Fault.Invalid
              verify "prior to limit or invalid" {
                (Date("2024-01-30"), CalendarDuration.Days(1), Date("2024-01-31")) == Date("2024-01-30")
                (Date("2024-01-30"), CalendarDuration.Days(1), Date("2024-01-30")) rejects Fault.Invalid
                (Date("2024-01-31"), CalendarDuration.Months(1), Date("2024-12-31")) rejects CalendarShiftFault.NoSuchDayInMonth
              }
            { return day; }
            """);

        var run = VerifyRunner.Run(_root);
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(
            [DiagnosticCodes.EffectfulCallInCheckClause, DiagnosticCodes.DeadContractMember],
            errors.Select(d => d.Code).OrderBy(code => code, StringComparer.Ordinal));
        var call = Assert.Single(errors, d => d.Code == DiagnosticCodes.EffectfulCallInCheckClause);
        Assert.Equal(7, call.Location.Line);
        Assert.Contains("CalendarShiftFault", call.Message);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void ARejectingTemporalCallInACheckPayload_ReturnsThroughItsChannel()
    {
        var source = """
            module Test.CheckPayload

            error Fault { Bad(When: Instant) }

            pure FromCheck(local: LocalDateTime, zone: Zone, allow: Boolean): Boolean
              rejects Fault | DaylightSavingFault
              check allow rejects Fault.Bad(local.at(zone))
              verify "allow" {
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, true) == true
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc, false) rejects Fault.Bad(Instant("2026-03-29T02:30:00Z"))
                (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"), false) rejects DaylightSavingFault.SkippedByDaylightSaving
                (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"), false) rejects DaylightSavingFault.AmbiguousByDaylightSaving
              }
            { return allow; }
            """;

        AssertRows(source, 4);
    }

    private void AssertRows(string source, int count, bool allowUnusedRejection = false)
    {
        var rows = RunRows(source, allowUnusedRejection: allowUnusedRejection);
        Assert.Equal(count, rows.Length);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private VerificationResult[] RunRows(string source, bool allowDeadCheck = false, bool allowUnusedRejection = false)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && !(allowUnusedRejection && d.Code == "TRULIC3003"));
        File.WriteAllText(Path.Combine(_root, "Module.trulic"), source);
        var config = allowUnusedRejection ? Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC3003"] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        } : null;
        var run = VerifyRunner.Run(_root, config: config);
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && !(allowUnusedRejection && d.Code == "TRULIC3003"));
        Assert.Equal(allowDeadCheck
            ? [("TRULIC3022", 11, 7, "F: check leaf (line 11) is never false: the conditions on lines 10 and 11 leave no input that makes it false. Remove it.")]
            : [], errors.Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message)));
        return run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
    }
}
