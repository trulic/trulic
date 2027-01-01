using System.Collections.Immutable;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.DiscoveryPolicy;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Discovery;

/// <summary>What a candidate compares the result with.</summary>
internal enum CandidateSource
{
    /// <summary>A number among the results of the rule.</summary>
    Result,

    /// <summary>An input of the rule. Only the wider search asks it.</summary>
    Input,

    /// <summary>Zero. Only the wider search asks it.</summary>
    Zero,
}

/// <summary>A limit that the rule could have. <paramref name="Shown"/> is the number or the input it names, and
/// <paramref name="Constant"/> the named constant that supplies the number. An input has no <paramref name="Number"/>.</summary>
internal sealed record DiscoveryCandidate(
    BoundModule Module, BoundFunctionDecl Function, Side Side, BoundExpr Value, CandidateSource Source,
    string Shown, Rational? Number, string? Constant = null)
{
    internal string Target => Module.Name + "." + Function.Name;

    internal string Description => (Side == Side.AtMost ? "at most " : "at least ")
        + (Constant is { } name ? $"{name} ({Shown})" : Shown);

    internal string Operator => Side == Side.AtMost ? "<=" : ">=";

    internal DiscoveryCandidate ForRevision(RevisionRule rule)
    {
        var function = rule.Function;
        var at = function.Location;
        BoundExpr value;
        if (Number is { } number)
        {
            // A reference to the old constant would resolve to the candidate's new value.
            var kind = function.ReturnType.BaseTypeName(rule.Module.Analysis)!;
            var type = BoundType.Made(kind, new BoundTypeIdentity.BuiltIn(kind), [], at);
            value = new BoundLiteral(Synthesis.NoSyntax, type, kind == "Integer" ? LiteralKind.Integer : LiteralKind.Decimal,
                number.ToString()) { Synthesized = true, SynthesizedAt = at };
        }
        else
        {
            var parameter = function.Parameters.Single(p => p.Name == Shown);
            value = Binder(parameter.Name, parameter.Type, at);
        }
        return this with { Module = rule.Module, Function = function, Value = value };
    }

    /// <summary>The candidate as a claim about every input of the rule. The interpreter tells the claims of a rule apart
    /// by their location, so claims that run together need a different <paramref name="place"/>.</summary>
    internal BoundForall Claim(int place = 0)
    {
        var at = new SourceLocation(Function.Location.Line, Function.Location.Column + place);
        var inputs = Function.Parameters.Select(p =>
        {
            var slot = new BoundRowSlot(p.Name, BoundRowSlotKind.Parameter, null, p.Type.Type);
            return new BoundRowInput(Synthesis.NoSyntax, Binder(p.Name, p.Type, at), slot) { Synthesized = true, SynthesizedAt = at };
        }).ToImmutableArray();
        var expectation = new BoundExpectation(Synthesis.NoSyntax, Value, Operator, null, null, null) { Synthesized = true, SynthesizedAt = at };
        return Forall([.. Function.Parameters.Select(p => Binding(p.Name, p.Type, at))],
            new BoundVerifyRow(Synthesis.NoSyntax, inputs, [.. inputs.Select(input => input.Slot!)], expectation,
                SubjectExplicit: false, StartsFromState: false)
            { Synthesized = true, SynthesizedAt = at }, at);
    }

    /// <summary>The same limit as a claim about every value of the result type, without the rule.</summary>
    internal BoundForall TypeClaim()
    {
        const string value = "value";
        var at = Function.Location;
        var expectation = new BoundExpectation(Synthesis.NoSyntax, null, "==", null, null, null)
        {
            Law = Test(Binder(value, Function.ReturnType, at), at),
            Synthesized = true,
            SynthesizedAt = at,
        };
        return Forall([Binding(value, Function.ReturnType, at)],
            new BoundVerifyRow(Synthesis.NoSyntax, [], [], expectation, SubjectExplicit: false, StartsFromState: false)
            { Synthesized = true, SynthesizedAt = at }, at);
    }

    /// <summary>The limits of one rule as one claim. Its only assertion tests each result against all of them, so the
    /// interpreter runs the rule once for each input.</summary>
    internal static BoundForall Joined(IReadOnlyList<DiscoveryCandidate> limits)
    {
        var claim = limits[0].Claim();
        var row = claim.Rows[0];
        var at = claim.Location;
        var result = new BoundIt(Synthesis.NoSyntax, limits[0].Function.ReturnType.Type, null) { Synthesized = true, SynthesizedAt = at };
        var tests = limits.Select(limit => new BoundExpectationItem(Synthesis.NoSyntax, null, limit.Test(result, at), null)
        { Synthesized = true, SynthesizedAt = at });
        return claim with
        {
            Rows = [row with { Expectation = row.Expectation with { Equality = null, Comparison = "==", PatternItems = [.. tests] } }],
        };
    }

    private BoundBinary Test(BoundExpr result, SourceLocation at) =>
        new(Synthesis.NoSyntax, BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], at), result, Operator, Value)
        { Synthesized = true, SynthesizedAt = at };

    // The fixed name keeps the key, and so the saved answer, independent of the names that authors give their claims.
    private static BoundForall Forall(ImmutableArray<BoundForallBinding> bindings, BoundVerifyRow row, SourceLocation at) =>
        new(Synthesis.NoSyntax, "discovery", bindings, null, [row], [], null) { Synthesized = true, SynthesizedAt = at };

    private static BoundForallBinding Binding(string name, BoundTypeRef type, SourceLocation at) =>
        new(Synthesis.NoSyntax, name, ScopeType.Of(type), type.Type, UsedAtTwoTypes: false) { Synthesized = true, SynthesizedAt = at };

    internal static BoundExpr Binder(string name, BoundTypeRef type, SourceLocation at) =>
        new BoundBinderReference(Synthesis.NoSyntax, type.Type, name, null) { Synthesized = true, SynthesizedAt = at };
}

/// <summary>Reads the candidates of a rule from its typed form. Names, comments and labels play no part.</summary>
internal static class DiscoveryCandidates
{
    private static readonly string[] Numeric = ["Integer", "Decimal", "Rational"];

    private sealed record Result(BoundExpr Value, Rational Number, string Shown, string? Constant);

    private sealed record Requirement(Comparison? Comparison, Rational? Number, string? Input);

    /// <summary>Why the search cannot ask about the results of <paramref name="function"/>, or null when it can.</summary>
    internal static string? Unsupported(BoundModule module, BoundFunctionDecl function, Func<ExternTaintAnalyzer> taint)
    {
        if (function.Kind != FunctionKind.Pure || function.Body is null) return "it is not a pure rule";
        if (module.Analysis.FunctionEmits(module.Name, function.Name)) return "it emits events";
        if (function.Parameters.IsEmpty) return "it takes no input";
        if (Array.IndexOf(Numeric, function.ReturnType.BaseTypeName(module.Analysis)) < 0) return "its result is not a number";
        return taint().ReachesExtern(module.Name + "." + function.Name) ? "it reaches host code" : null;
    }

    internal static IEnumerable<DiscoveryCandidate> Of(BoundModule module, BoundFunctionDecl function, bool wide)
    {
        var stated = Stated(module, function).ToList();
        var whole = function.ReturnType.BaseTypeName(module.Analysis) == "Integer";
        var results = Results(module, function).ToList();
        Rational zero = 0L;
        Rational? lowest = null;
        if (results.Count > 0)
        {
            var (upper, lower) = (results[0], results[0]);
            foreach (var result in results)
            {
                if (result.Number > upper.Number) upper = result;
                if (result.Number < lower.Number) lower = result;
            }
            lowest = lower.Number;
            if (!Known(Side.AtMost, upper.Number)) yield return Limit(Side.AtMost, upper);
            if (!Known(Side.AtLeast, lower.Number)) yield return Limit(Side.AtLeast, lower);
        }
        if (!wide) yield break;

        foreach (var input in function.Parameters.Where(p => Comparable(module, p.Type, function.ReturnType)))
            foreach (var side in new[] { Side.AtMost, Side.AtLeast })
                if (!stated.Any(s => s.Input == input.Name && s.Comparison is { } comparison
                    && DiscoveryPolicyFunctions.AlreadyStated(side, comparison, zero, zero, whole: false)))
                    yield return new(module, function, side,
                        DiscoveryCandidate.Binder(input.Name, input.Type, function.Location), CandidateSource.Input, input.Name, null);
        if (lowest != zero && !Known(Side.AtLeast, zero))
            yield return new(module, function, Side.AtLeast, DecisionNumber.Of(0, function.Location), CandidateSource.Zero, "0", zero);

        bool Known(Side side, Rational limit) => stated.Any(s => s.Number is { } number && s.Comparison is { } comparison
            && DiscoveryPolicyFunctions.AlreadyStated(side, comparison, number, limit, whole));

        DiscoveryCandidate Limit(Side side, Result result) =>
            new(module, function, side, result.Value, CandidateSource.Result, result.Shown, result.Number, result.Constant);
    }

    /// <summary>The numbers and the named constants that the rule returns.</summary>
    private static IEnumerable<Result> Results(BoundModule module, BoundFunctionDecl function)
    {
        foreach (var leaf in Returned(function.Body!).SelectMany(ResultFlow.Leaves))
        {
            var value = HirBinder.Unwrap(leaf);
            if (NumberOf(module, value) is not { } found) continue;
            // A literal keeps the digits that the author wrote, such as 4.90.
            var shown = Digits(Written(module, value)) ?? EvaluatedObject.Describe(found.Value)!;
            yield return new(value, found.Number, shown, (value as BoundConstReference)?.Name);
        }
    }

    private static string? Digits(BoundExpr? value) => value switch
    {
        BoundLiteral literal => literal.Value,
        BoundUnary { Operator: "-" } minus when HirBinder.Unwrap(minus.Operand) is BoundLiteral literal => "-" + literal.Value,
        _ => null,
    };

    private static BoundExpr? Written(BoundModule module, BoundExpr value) =>
        value is not BoundConstReference { Symbol: BoundDeclarationSymbol constant } ? value
        : module.Analysis.VisibleModules.FirstOrDefault(m => m.Name == constant.Module) is { } declaring
            && module.Declaring(declaring).Declaration<BoundConstDecl>(constant.Name)?.Value is { } definition
            ? HirBinder.Unwrap(definition) : null;

    private static IEnumerable<BoundExpr> Returned(BoundBlock body)
    {
        var pending = new Stack<BoundNode>([body]);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            // A lambda returns to its caller, and not from the rule.
            if (node is BoundLambda) continue;
            if (node is BoundReturn { Value: { } value }) yield return value;
            foreach (var child in HirWalk.Children(node).Reverse()) pending.Push(child);
        }
        if (body.Result is { } result) yield return result;
    }

    private static (object Value, Rational Number)? NumberOf(BoundModule module, BoundExpr value)
    {
        // Most limits are literals, and the judge of constants reads the whole project first.
        if (Digits(value) is not null && DivisionGuardAnalyzer.AsNumericLiteral(value) is { } literal) return (literal, literal);
        object? found = null;
        var symbol = value is BoundPath path && ReadsNumber(path.Parts.Skip(1)) ? path.Head : (value as BoundConstReference)?.Symbol;
        var known = symbol is BoundDeclarationSymbol constant
            ? module.TryConstantValue(constant, out found)
            : value is BoundLiteral or BoundUnary or BoundBinary && CoreJudge.For(module.Analysis).TryConstant(value, module, out found);
        while (found is EvaluatedAlias alias) found = alias.Value;
        return !known ? null : found switch
        {
            long number => (found, number),
            BigInteger number => (found, new Rational(number)),
            decimal number => (found, number),
            Rational number => (found, number),
            _ => null,
        };
    }

    private static bool Comparable(BoundModule module, BoundTypeRef input, BoundTypeRef result) =>
        input.Type is { } left && result.Type is { } right && (ModuleAnalysis.SameType(left, right)
            || input.BaseTypeName(module.Analysis) == result.BaseTypeName(module.Analysis)
                && (left.Identity is BoundTypeIdentity.BuiltIn || right.Identity is BoundTypeIdentity.BuiltIn));

    /// <summary>What a claim of the rule or its built-in type already says about each result, for every input: a
    /// comparison with a number or with an input.</summary>
    private static IEnumerable<Requirement> Stated(BoundModule module, BoundFunctionDecl function)
    {
        (Rational Least, Rational Most)? range = function.ReturnType.BaseTypeName(module.Analysis) switch
        {
            "Integer" => (long.MinValue, long.MaxValue),
            "Decimal" => (decimal.MinValue, decimal.MaxValue),
            _ => null,
        };
        if (range is { } ends)
        {
            yield return new(Comparison.GreaterOrEqual, ends.Least, null);
            yield return new(Comparison.LessOrEqual, ends.Most, null);
        }

        foreach (var claim in function.Forall.Where(claim => claim.Where is null))
        {
            foreach (var row in claim.Rows)
            {
                var inputs = row.InputsBySlot().ToDictionary(input => input.Slot!.Name, input => input.Value, StringComparer.Ordinal);
                var subject = !row.IsLaw && Covers(claim, inputs, out var binders) ? binders : null;
                // A call that rejects takes its inputs out of the claim, so it must be the rule on the inputs of the limit.
                var narrowing = ClaimDomain.Narrowing(module, row, module.Name + "." + function.Name, function)
                    .Select(call => call.Node is BoundExpr other ? Applied(claim, other) : subject);
                foreach (var (comparison, value, about) in Said(claim, row, subject))
                    if (narrowing.All(other => other is not null && about.All(input => other.GetValueOrDefault(input.Key) == input.Value)))
                        yield return Read(comparison, value, about);
            }
        }

        // Each comparison of a result with a value, with the binders behind the inputs of that result.
        IEnumerable<(string Comparison, BoundExpr Value, Dictionary<string, string> About)> Said(
            BoundForall claim, BoundVerifyRow row, Dictionary<string, string>? subject)
        {
            if (row.Expectation.Law is { } law) return Comparisons(law, value => Applied(claim, value));
            // Inside a pattern, value is the result and hides an input of that name.
            var said = (row.Expectation.PatternItems ?? []).Where(item => item.Predicate is not null)
                .SelectMany(item => Comparisons(item.Predicate!, part =>
                    NameOf(part) == "value" || ReadsNumber(Bare(part)) ? subject
                    : Applied(claim, part) is { } applied && !applied.ContainsKey("value") ? applied : null));
            if (subject is null) return said;
            if (row.Expectation.Equality is { } equal) said = said.Append((row.Expectation.Comparison, equal, subject));
            return said.Concat((row.Expectation.PatternItems ?? [])
                .Where(item => item.Field is { } field && ReadsNumber(field.Path)).Select(item => ("==", item.Field!.Value, subject)));
        }

        IEnumerable<(string Comparison, BoundExpr Value, Dictionary<string, string> About)> Comparisons(
            BoundExpr condition, Func<BoundExpr, Dictionary<string, string>?> result)
        {
            if (HirBinder.Unwrap(condition) is not BoundBinary binary) return [];
            if (binary.Operator == "&&") return Comparisons(binary.Left, result).Concat(Comparisons(binary.Right, result));
            return (result(binary.Left), result(binary.Right)) switch
            {
                ({ } left, null) => [(binary.Operator, binary.Right, left)],
                (null, { } right) => [(Turned(binary.Operator), binary.Left, right)],
                _ => [],
            };
        }

        Dictionary<string, string>? Applied(BoundForall claim, BoundExpr value)
        {
            if (Bare(value) is not BoundCall call || call.Arguments.Length != function.Parameters.Length
                || HirBinder.Unwrap(call.Callee) is not BoundIt && !(call.Target is BoundDeclarationSymbol target
                    && target.Module == module.Name && target.Name == function.Name)) return null;
            var inputs = function.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First.Name, pair => pair.Second, StringComparer.Ordinal);
            return Covers(claim, inputs, out var binders) ? binders : null;
        }

        // The inputs range over every value of their types only when each one is a binder of its own.
        bool Covers(BoundForall claim, IReadOnlyDictionary<string, BoundExpr> inputs, out Dictionary<string, string> binders)
        {
            binders = new(StringComparer.Ordinal);
            foreach (var parameter in function.Parameters)
            {
                if (!inputs.TryGetValue(parameter.Name, out var value)
                    || HirBinder.Unwrap(value is BoundFieldInit named ? named.Value : value) is not BoundReference binder
                    || claim.Bindings.FirstOrDefault(b => b.Name == binder.Name)?.Type is not { } range
                    || parameter.Type.Type is not { } slot || !ModuleAnalysis.SameType(range, slot)
                    || !binders.TryAdd(binder.Name, parameter.Name)) return false;
            }
            return true;
        }

        Requirement Read(string comparison, BoundExpr value, Dictionary<string, string> binders)
        {
            return new(comparison switch
            {
                "<" => Comparison.Less,
                "<=" => Comparison.LessOrEqual,
                ">" => Comparison.Greater,
                ">=" => Comparison.GreaterOrEqual,
                "==" => Comparison.Equal,
                _ => null,
            }, NumberOf(module, Bare(value))?.Number, NameOf(value) is { } binder ? binders.GetValueOrDefault(binder) : null);
        }
    }

    /// <summary>Whether the path reads the number of an alias: one <c>Value</c> for each alias in the chain.</summary>
    private static bool ReadsNumber(IEnumerable<string> path) => path.Any() && path.All(part => part == "Value");

    private static bool ReadsNumber(BoundExpr field) => field is BoundFieldReference { Name: "Value" }
        || field is BoundPath { Head: BoundFieldSymbol } path && ReadsNumber(path.Parts);

    /// <summary>The expression without the <c>.Value</c> that reads the number of an alias.</summary>
    private static BoundExpr Bare(BoundExpr value)
    {
        var bare = HirBinder.Unwrap(value);
        while (bare is BoundMemberAccess { Member: "Value" } read) bare = HirBinder.Unwrap(read.Object);
        return bare;
    }

    private static string? NameOf(BoundExpr value) => Bare(value) switch
    {
        BoundReference reference => reference.Name,
        BoundPath path when ReadsNumber(path.Parts.Skip(1)) => path.Parts[0],
        _ => null,
    };

    private static string Turned(string comparison) => comparison switch
    {
        "<" => ">",
        "<=" => ">=",
        ">" => "<",
        ">=" => "<=",
        _ => comparison,
    };
}
