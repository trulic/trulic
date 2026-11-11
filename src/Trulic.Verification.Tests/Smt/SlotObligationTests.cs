using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class SlotObligationTests
{
    private static ProofDischargeEngine.Result Discharge(string source) =>
        Discharge(source, compileCheckRefuses: false);

    private static ProofDischargeEngine.Result Discharge(string source, bool compileCheckRefuses)
    {
        var module = TrulicParser.Parse(DeclareDomainTypes(source));
        AssertCompileCheckVerdict(module, compileCheckRefuses);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static string DeclareDomainTypes(string source)
    {
        var moduleLineEnd = source.IndexOf('\n', source.IndexOf("module ", StringComparison.Ordinal));
        return source.Insert(moduleLineEnd + 1, "\ntype Money: Decimal\n");
    }

    private static string ResultType(Term term) => term.Name switch
    {
        "integer" => "Integer",
        "decimal" or "money" => "Decimal",
        "rational" or "dividedInteger" or "roundedInteger" or "roundedFloorInteger" => "Rational",
        _ => throw new InvalidOperationException("Unregistered term type"),
    };

    private static bool CompileCheckRefuses(Term term, string slot)
    {
        var source = ResultType(term);
        var target = slot == "Money" ? "Decimal" : slot;
        return source switch
        {
            "Integer" => false,
            "Decimal" => target == "Integer",
            "Rational" => target != "Rational",
            _ => throw new InvalidOperationException(),
        };
    }

    private static bool NarrowsIntoAnIntegerSlot(Term term, string slot) => CompileCheckRefuses(term, slot);
    private static bool CallArgumentRefuses(Term term, string slot) => CompileCheckRefuses(term, slot);

    private static string BoundName(string binding) => binding.Split(':')[0].Trim();

    private static string DeclaredType(string binding) => binding.Split(':')[1].Trim();

    private static Term TermNamed(string name) =>
        Terms.Single(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    private static Term TermForSpelling(string spelling) =>
        Terms.Single(t => string.Equals(t.Spelling, spelling, StringComparison.Ordinal));

    private static void AssertCompileCheckVerdict(ModuleDecl module, bool compileCheckRefuses)
    {
        var errors = SemanticAnalyzer.Analyze(new[] { module }).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var authorTier = errors
            .Where(d => d.Code == DiagnosticCodes.DivisionResultRequiresExactConversion
                     || d.Code == DiagnosticCodes.ScalarSlotTypeMismatch)
            .ToList();

        Assert.Equal(compileCheckRefuses, authorTier.Count > 0);

        var rest = errors.Except(authorTier)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(rest.Count == 0,
            "Fixture is not analysis-clean, so VerifyRunner would abort before discharge:\n  "
            + string.Join("\n  ", rest));
    }

    private static string Lit(string slot) => slot is "Decimal" or "Money" ? "3.0" : "3";


    private static string Contradict(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
  verify ""doubles"" {{ (0) == 0 }}
  verify ""twice is at or above n"" forall (n: {slot}) where n >= 0 {{
    ({term}) >= n
  }}
{{
  return n + n;
}}
";

    [Theory]
    [InlineData("Integer")]
    public void RowInputTuple_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(Contradict("n / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    public void RowInputTuple_NeitherSpelling_IsProven(string slot)
    {
        // The bare spelling's overflow has a Z3 input the run confirms; the
        // `/ 1` spelling's slot cannot carry the obligation, so it refuses.
        var bare = Discharge(Contradict("n", slot));
        var divided = Discharge(Contradict("n / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        ReachableDefect.IsFailedByZ3(bare, DefectKind.ArithmeticOverflow);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, divided.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, divided.Reason);
    }

    private static string CalleeArg(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
  verify ""doubles"" {{ (0) == 0 }}
{{
  return n + n;
}}

pure Caller(m: {slot}): {slot}
  verify ""concrete"" {{ (0) == 0 }}
  verify ""caller is at or above m"" forall (m: {slot}) where (m >= 0) {{
    (m) <= Twice({term})
  }}
{{
  return m;
}}
";

    [Theory]
    [InlineData("Integer")]
    public void CalleeArgument_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(CalleeArg("m / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    public void CalleeArgument_NeitherSpelling_IsProven(string slot)
    {
        var bare = Discharge(CalleeArg("m", slot));
        var divided = Discharge(CalleeArg("m / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        ReachableDefect.IsFailedByZ3(bare, DefectKind.ArithmeticOverflow);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, divided.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, divided.Reason);
    }

    [Theory]
    [MemberData(nameof(RefusalDetails))]
    public void TheRefusalDetail_IsPinnedWhole(string source, string expected)
    {
        var r = Discharge(source, compileCheckRefuses: true);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(expected, r.Detail);
    }

    public static TheoryData<string, string> RefusalDetails()
    {
        static string Detail(string slot, string name, string site) =>
            $"{site} is `Rational` and parameter `{name}` requires `{slot}`; use an explicit exact representation conversion";

        return new TheoryData<string, string>
        {
            { Contradict("n / 1", "Integer"), Detail("Integer", "n", "row input `n`") },
            { CalleeArg("m / 1", "Integer"), Detail("Integer", "n", "argument 1 to `Twice`") },
        };
    }

    [Fact]
    public void TheRefusal_UsesTrulicVocabulary_NotZ3SortNames()
    {
        var r = Discharge(Contradict("n / 1", "Integer"), compileCheckRefuses: true);

        Assert.Contains("`Integer`", r.Detail, StringComparison.Ordinal);
        Assert.Contains("explicit exact representation conversion", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`Int`", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Real", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("sort", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("n / 1", "n: Integer")]
    [InlineData("d", "d: Decimal")]
    [InlineData("y", "y: Money")]
    public void TheRefusal_ClaimsNothingAboutTheValue(string term, string binding)
    {
        var r = Discharge($@"
module T

pure F(p: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == 3
  }}
{{
  return 3;
}}
", CompileCheckRefuses(TermForSpelling(term), "Integer"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("explicit exact representation conversion", r.Detail,
            StringComparison.Ordinal);
        Assert.DoesNotContain("is not a whole number", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("narrowing", r.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("n / 1", "n: Integer")]
    [InlineData("d", "d: Decimal")]
    [InlineData("y", "y: Money")]
    public void TheRefusal_NamesTheRecordedSourceType(string term, string binding)
    {
        var r = Discharge($@"
module T

pure F(p: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == 3
  }}
{{
  return 3;
}}
", CompileCheckRefuses(TermForSpelling(term), "Integer"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains(term == "n / 1" ? "`Rational`" : "`Decimal`", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRefusal_DoesNotPromiseAnOutcomeTheEngineCannotReach()
    {
        var r = Discharge(Contradict("n / 1", "Integer"), compileCheckRefuses: true);

        Assert.DoesNotContain("rounded", r.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("can promise", r.Detail, StringComparison.Ordinal);
        Assert.Contains("explicit exact representation conversion", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("conjecture", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAdviceIsReachable_WritingTheInputAtTheSlotsType_RemovesThisRefusal()
    {
        var r = Discharge(Contradict("n", "Integer"));

        Assert.DoesNotContain("not a whole number", r.Detail ?? "", StringComparison.Ordinal);
        Assert.Contains("overflow", r.Detail ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void ALiteralRowInput_IsCheckedAtTheSlotsRange()
    {
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
  verify ""bumps"" { (1) == 2 }
  verify ""bump stays in range"" forall (n: Integer) {
    (9223372036854775807) >= 0
  }
{
  return n + 1;
}
");
        ReachableDefect.IsFailedByZ3(r, DefectKind.ArithmeticOverflow);
    }


    private readonly record struct Term(
        string Name,
        string Binding,
        string Spelling,
        bool IsPlainDivision = false,
        bool IsRounded = false);

    private static readonly Term[] Terms =
    {
        new("integer", "n: Integer", "n"),
        new("decimal", "d: Decimal", "d"),
        new("rational", "q: Rational", "q"),
        new("money", "y: Money", "y"),
        new("dividedInteger", "n: Integer", "n / 1", IsPlainDivision: true),
        new("roundedInteger", "n: Integer", "n / 2 rounded Ceiling to 0", IsRounded: true),
        new("roundedFloorInteger", "n: Integer", "n / 2 rounded Floor to 0"),
    };

    private static readonly string[] Slots = { "Integer", "Decimal", "Money", "Rational" };

    private static bool ExpectRefusal(string termName, string slot) => CompileCheckRefuses(TermNamed(termName), slot);

    public static TheoryData<string, string, string, string> Grid()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var term in Terms)
            foreach (var slot in Slots)
            {
                data.Add(term.Name, term.Binding, term.Spelling, slot);
            }
        return data;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void Grid_RowInputTuple(string termName, string binding, string term, string slot)
    {
        var r = Discharge($@"
module T

pure F(p: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == {Lit(slot)}
  }}
{{
  return {Lit(slot)};
}}
", CompileCheckRefuses(TermForSpelling(term), slot));
        AssertCell(termName, slot, r);
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void Grid_CalleeArgument(string termName, string binding, string term, string slot)
    {
        var r = Discharge($@"
module T

pure Callee(p: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
{{
  return p;
}}

pure Caller(m: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}, m: Integer) where Callee({term}) == Callee({term}) {{
    (m) == m
  }}
{{
  return m;
}}
", CallArgumentRefuses(TermForSpelling(term), slot));
        AssertCell(termName, slot, r);
    }

    private static void AssertCell(string termName, string slot, ProofDischargeEngine.Result r)
    {
        if (ExpectRefusal(termName, slot))
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
            Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        }
        else
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
        }
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void DecoratedDivision_RequiresAnExactRepresentationConversion(string slot)
    {
        var term = TermNamed("roundedInteger");
        var r = Discharge($@"
module T

pure F(p: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall ({term.Binding}) {{
    ({term.Spelling}) == ({term.Spelling})
  }}
{{
  return p;
}}
", NarrowsIntoAnIntegerSlot(term, slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("explicit exact representation conversion", r.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void ConstMintedSites_DischargeCleanly_AtEverySlotType(string slot)
    {
        var r = Discharge($@"
module T

pure F(q: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall (q: {slot}) {{
    (q) == q
  }}
{{
  return q;
}}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void EveryBindingSite_ReachesTheSeam_AndOnlyTheSeamSeeds()
    {
        var seed = typeof(SmtExprEncoder).GetMethod(
            nameof(SmtExprEncoder.SeedIntWidth),
            BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(seed);

        Assert.Equal(new[] { "BindIntoSlot" }, CallSiteCounts(seed!).Keys.ToArray());

        var bind = typeof(SmtEncoder).GetMethod("BindIntoSlot",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(bind);

        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["DischargeInternal"] = 1,
                ["EncodeAssertion"] = 1,
                ["EncodeCall"] = 1,
                ["EncodeOutcomes"] = 2,
            },
            CallSiteCounts(bind!));
    }

    private static Dictionary<string, int> CallSiteCounts(MethodInfo target)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var method in typeof(SmtEncoder).GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var n = CalledMethods(method).Count(c =>
                c.MetadataToken == target.MetadataToken && c.Module == target.Module);
            if (n > 0) counts[method.Name] = counts.TryGetValue(method.Name, out var had) ? had + n : n;
        }
        return counts;
    }

    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null) yield break;
        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method is MethodInfo generic ? generic.GetGenericArguments() : Type.EmptyTypes;
        foreach (var token in CallTokens(il))
        {
            MethodBase? resolved = null;
            try { resolved = module.ResolveMethod(token, typeArgs, methodArgs); }
            catch (ArgumentException) { /* vararg / generic edge — never the seed call */ }
            if (resolved is not null) yield return resolved;
        }
    }

    private static IEnumerable<int> CallTokens(byte[] il)
    {
        for (var i = 0; i < il.Length;)
        {
            OpCode op;
            if (il[i] == 0xFE)
            {
                if (i + 1 >= il.Length) yield break;
                op = TwoByteOpCodes[il[i + 1]];
                i += 2;
            }
            else
            {
                op = OneByteOpCodes[il[i]];
                i += 1;
            }

            var size = OperandSize(op.OperandType, il, i);
            if (size < 0 || i + size > il.Length) yield break;
            if ((op == OpCodes.Call || op == OpCodes.Callvirt) && size == 4)
            {
                yield return BitConverter.ToInt32(il, i);
            }
            i += size;
        }
    }

    private static int OperandSize(OperandType type, byte[] il, int at) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI
            or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => at + 4 <= il.Length
            ? 4 + (BitConverter.ToInt32(il, at) * 4)
            : -1,
        _ => -1,
    };

    private static readonly OpCode[] OneByteOpCodes = BuildOpCodes(single: true);
    private static readonly OpCode[] TwoByteOpCodes = BuildOpCodes(single: false);

    private static OpCode[] BuildOpCodes(bool single)
    {
        var table = new OpCode[256];
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            if (single && op.Size == 1) table[op.Value & 0xFF] = op;
            else if (!single && op.Size == 2) table[op.Value & 0xFF] = op;
        }
        return table;
    }


    [Fact]
    public void AnIfOverAnIntegerAndADecimal_InAWhereClause_StaysQuiet()
    {
        var r = Discharge(@"
module T

pure F(p: Decimal): Decimal
  verify ""concrete"" { (3.0) == 3.0 }
  verify ""identity"" forall (n: Integer, p: Decimal) where (if (n > 0) { n } else { p }) >= 0 {
    (p) == p
  }
{
  return p;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void AnIfOverAnIntegerAndADecimal_InAnEmittedBody_StaysQuiet()
    {
        var r = Discharge(@"
module T

pure Pick(flag: Boolean, n: Integer, d: Decimal): Decimal
  verify ""picks the decimal"" { (false, 1, 2.0) == 2.0 }
  verify ""pick is one of its inputs"" forall (flag: Boolean, n: Integer, d: Decimal) {
    (flag, n, d) == (if (flag) { n } else { d })
  }
{
  return if (flag) { n } else { d };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void DecimalArithmeticReachingNoSlot_IsDisproven_NotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  verify ""concrete"" { (3) == 3 }
  verify ""twice is at or above n"" forall (n: Integer) {
    (n) <= (n / 1) + (n / 1)
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.Equal(VerificationFailureReason.ProofDisproven, r.Reason);
        Assert.Contains("-1", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DecimalArithmeticInAWhereClause_IsNotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  verify ""concrete"" { (3) == 3 }
  verify ""identity"" forall (n: Integer) where (((n / 1) + (n / 1)) >= 0) {
    (n) == n
  }
{
  return n;
}
");
        Assert.NotEqual(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }


    [Fact]
    public void TheIntSortFamily_IsExactlyTheNamesCarryingARuntimeWidth()
    {
        var onIntSort = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(n => SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(n)
                is SmtEncodingPolicy.SmtSort.Variants.IntSort)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            new[] { "Date", "Duration", "Instant", "Integer", "Time" },
            onIntSort);

        Assert.All(onIntSort, n =>
            Assert.True(
                SmtExprEncoder.WidthForBaseType(n) != SmtExprEncoder.IntWidth.Unset
                || SmtTypeMapping.TemporalDomain(n) is not null
                || string.Equals(n, "Duration", StringComparison.Ordinal),
                $"`{n}` reaches IntSort carrying neither a runtime width nor a host range"));
    }
}
