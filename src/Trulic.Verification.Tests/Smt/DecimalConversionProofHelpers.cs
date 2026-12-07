using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

internal static class DecimalConversionProofTests
{
    private static (FunctionDecl Function, ModuleAnalysis Analysis, Diagnostic[] Errors) Fixture(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        return (module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0), ModuleAnalysis.Build(module), errors);
    }

    internal static void AssertResult(ProofDischargeEngine.Result result, string source,
        Func<ConjectureSampler.ReplayResult, ConjectureSampler.ReplayResult>? observeReplay = null,
        Func<IReadOnlyDictionary<string, object>, IReadOnlyDictionary<string, object>>? observeInput = null) =>
        DecimalConversionProof.AssertResult(result, Evidence(result, source, observeInput), observeReplay);

    private static DecimalConversionProof.FixtureEvidence Evidence(ProofDischargeEngine.Result result, string source,
        Func<IReadOnlyDictionary<string, object>, IReadOnlyDictionary<string, object>>? observeInput = null)
    {
        var (function, analysis, errors) = Fixture(source);
        var block = function.ForallBlocks[0];
        var names = block.Bindings.Select(b => b.Name).ToArray();
        var slots = block.Bindings.Select(b => (b.Name, ForallBindingTypes.Resolved(b, analysis.Typed)!));
        var (values, complete) = EquivalenceWitness.Values(slots, analysis, result.Witness);
        var observedValues = values is null || observeInput is null ? values : observeInput(values);
        var actual = errors.Length == 0 && result.Outcome == ProofDischargeEngine.Outcome.Failed && complete && values is not null
            ? ConjectureSampler.Replay(block, function, analysis, values)
            : (ConjectureSampler.ReplayResult?)null;
        return new(source, errors, names, values, complete, observedValues, actual);
    }
}

internal static class RoundingTieGridTests
{
    internal readonly record struct Q : IComparable<Q>
    {
        public Q(BigInteger num, BigInteger den)
        {
            if (den.IsZero) throw new DivideByZeroException();
            if (den.Sign < 0) (num, den) = (-num, -den);
            var gcd = BigInteger.GreatestCommonDivisor(num, den);
            (Num, Den) = gcd.IsOne || gcd.IsZero ? (num, den) : (num / gcd, den / gcd);
        }

        public BigInteger Num { get; }
        public BigInteger Den { get; }

        public static Q Parse(string text)
        {
            var slash = text.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0)
                return Parse(text[..slash]) / Parse(text[(slash + 1)..]);
            var negative = text.StartsWith('-');
            var digits = negative ? text[1..] : text;
            Assert.Matches(@"^\d+(\.\d+)?$", digits);
            var point = digits.IndexOf('.', StringComparison.Ordinal);
            var whole = BigInteger.Parse(digits.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            var den = point < 0 ? BigInteger.One : BigInteger.Pow(10, digits.Length - point - 1);
            return new Q(negative ? -whole : whole, den);
        }

        public static Q operator /(Q a, Q b) => new(a.Num * b.Den, a.Den * b.Num);
        public int CompareTo(Q other) => (Num * other.Den).CompareTo(other.Num * Den);
        public override string ToString() => Den.IsOne ? Num.ToString(CultureInfo.InvariantCulture) : $"{Num}/{Den}";
    }
}
