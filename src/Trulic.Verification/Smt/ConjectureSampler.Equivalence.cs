using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed class EquivalenceCalls
    {
        private readonly IReadOnlyList<ModuleDecl> _modules;
        private readonly CallGraph _graph;
        private readonly Dictionary<string, FunctionDecl> _functions = new(StringComparer.Ordinal);
        private readonly Dictionary<FunctionDecl, string> _owners = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, ModuleAnalysis> _analyses = new(StringComparer.Ordinal);
        private readonly HashSet<FunctionDecl> _active = new(ReferenceEqualityComparer.Instance);

        public EquivalenceCalls(ModuleAnalysis root)
        {
            _modules = root.BuiltOver;
            _graph = CallGraph.Build(_modules);
            _analyses[root.Module.Name] = root;
            foreach (var module in _modules)
            foreach (var function in module.Declarations.OfType<FunctionDecl>())
            {
                _functions[module.Name + "." + function.Name] = function;
                _owners[function] = module.Name;
            }
        }

        public object Evaluate(Interpreter caller, FunctionDecl owner, CallExpr call,
            Dictionary<string, object> env, ModuleDecl? checkOwner)
        {
            var (qualifier, name) = call.Target switch
            {
                IdentifierExpr identifier => ((string?)null, identifier.Name),
                QualifiedIdentifierExpr qualified => (string.Join(".", qualified.Parts.Take(qualified.Parts.Count - 1)), qualified.Parts[^1]),
                _ => throw new InterpreterUnknownException("equivalence call target"),
            };
            var callerModule = checkOwner?.Name ?? (_owners.TryGetValue(owner, out var declared) ? declared
                : throw new InterpreterUnknownException("equivalence call has no declaring module"));
            var target = _graph.Resolve(qualifier, name, callerModule);
            if (target is null || !_functions.TryGetValue(target, out var callee) || callee.Body is null || callee.Kind == FunctionKind.Extern)
                throw new InterpreterUnknownException($"equivalence call `{name}` has no executable pure target");
            var analysis = AnalysisOf(callee);
            if (call.Arguments.Count != callee.Params.Count) throw new InterpreterUnknownException("equivalence call arity");
            var arguments = callee.Params.Select((parameter, index) => (parameter.Name, Value: caller.Eval(call.Arguments[index], env)))
                .ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
            foreach (var capability in callee.Capabilities)
                if (env.TryGetValue(capability, out var value)) arguments[capability] = value;
            if (!_active.Add(callee)) throw new InterpreterUnknownException("recursive equivalence call");
            try
            {
                var interpreter = new Interpreter(callee, analysis.FunctionsByName, null, analysis, equivalence: true, equivalenceCalls: this);
                interpreter.Enter(callee);
                Interpreter.RequireChecksPass(callee, arguments, interpreter);
                return interpreter.EvalBlock(callee.Body, arguments);
            }
            finally { _active.Remove(callee); }
        }

        public Interpreter InterpreterFor(FunctionDecl function)
        {
            var analysis = AnalysisOf(function);
            return new Interpreter(function, analysis.FunctionsByName, null, analysis, equivalence: true, equivalenceCalls: this);
        }

        private ModuleAnalysis AnalysisOf(FunctionDecl function)
        {
            var moduleName = _owners[function];
            if (!_analyses.TryGetValue(moduleName, out var analysis))
                _analyses[moduleName] = analysis = ModuleAnalysis.Build(_modules.Single(module => module.Name == moduleName), _modules);
            return analysis;
        }
    }

    private sealed partial class Interpreter
    {
        private object EvalEquivalenceTable(TableExpr table, Dictionary<string, object> env)
        {
            var inputs = table.InputVars.Select(input => Eval(input, env)).ToArray();
            foreach (var row in table.Rows)
            {
                if (row.Patterns.Count != inputs.Length) throw new InterpreterUnknownException("table row arity");
                var bindings = new Dictionary<string, object>(env, env.Comparer);
                if (row.Patterns.Select((pattern, index) => PatternTakes(pattern, inputs[index], bindings)).All(takes => takes))
                    return row.Result is Block block ? EvalBlock(block, bindings) : Eval(row.Result, bindings);
            }
            throw new InterpreterUnknownException("no table row takes the input");
        }
    }

    private sealed record FiniteGen(IReadOnlyList<object> Values, IReadOnlyList<CheckClause> Checks, bool FillStrings = false) : ValueGen
    {
        public override bool HasChecks => Checks.Count > 0;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Seeded equivalence samples are reproducible test inputs, not security values.")]
    private static string RandomEquivalenceText(Random random) =>
        new(Enumerable.Range(0, random.Next(1, 13)).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray());

    private static string EquivalenceInputText(object? value) => value switch
    {
        string text => System.Text.Json.JsonSerializer.Serialize(text),
        RecordValue record => record.TypeName + " { " + string.Join(", ", record.Fields.Select(field => field.Key + ": " + EquivalenceInputText(field.Value))) + " }",
        _ => Show(value),
    };

    private static object[] StringBoundaries(IReadOnlyList<LiteralExpr> literals)
    {
        var values = literals.Where(literal => literal.Kind == LiteralKind.String)
            .Select(literal => literal.RawValue).Append("").Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToList();
        var unseen = "__trulic_unseen";
        while (values.Contains(unseen, StringComparer.Ordinal)) unseen += "_";
        values.Add(unseen);
        return values.Cast<object>().ToArray();
    }

    private static List<object> EquivalenceBoundaries(string type, IReadOnlyList<CheckClause> checks,
        IReadOnlyList<LiteralExpr>? literals)
    {
        var values = BoundariesFor(type, checks).ToList();
        if (literals is null || !Generators.TryGetValue(type, out var generator)) return values;
        foreach (var literal in literals.Where(literal => literal.Kind is LiteralKind.Integer or LiteralKind.Decimal))
        {
            var number = Trulic.Runtime.Rational.ParseExact(literal.RawValue);
            foreach (var signed in new[] { number, -number })
            foreach (var offset in new[] { -1, 0, 1 })
            {
                var value = signed + offset;
                if (generator.Domain is { } domain && (value < domain.Min || value > domain.Max)) continue;
                object drawn;
                try
                {
                    drawn = type switch
                    {
                        "Integer" => new BigInteger(value.ToIntegerExact()),
                        "Decimal" => value.ToDecimalExact(),
                        "Rational" => value,
                        _ => throw new InterpreterUnknownException("unsupported numeric sampling boundary"),
                    };
                }
                catch (InvalidOperationException) { continue; }
                catch (OverflowException) { continue; }
                if (!values.Contains(drawn)) values.Add(drawn);
            }
        }
        return values;
    }

    private static IReadOnlyList<object> EquivalenceValues(ValueGen gen) => gen switch
    {
        ScalarGen scalar => scalar.Boundaries,
        FiniteGen finite => finite.Values,
        RecordGen record => RecordBoundaries(record),
        _ => [],
    };

    private static List<object> RecordBoundaries(RecordGen record)
    {
        var axes = record.Fields.Select(field => EquivalenceValues(field.Gen)).ToArray();
        if (axes.Any(axis => axis.Count == 0)) return [];
        var values = new List<object>();
        for (var field = 0; field < axes.Length; field++)
        foreach (var value in axes[field])
        {
            var fields = record.Fields.Select((slot, index) => (slot.Name, Value: index == field ? value : axes[index][0]))
                .ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
            values.Add(new RecordValue(record.TypeName, fields, record.EqualityFields));
        }
        return values;
    }

    internal static EquivalenceAssessment SampleEquivalence(
        FunctionDecl original, FunctionDecl candidate, ModuleAnalysis originalAnalysis, ModuleAnalysis candidateAnalysis,
        IReadOnlyList<LiteralExpr> literals, ulong seed, int count, CancellationToken cancellationToken,
        Action? sampleStarted = null, string? aliasOwner = null)
    {
        var attempted = 0;
        var compared = 0;
        var excluded = 0;
        var lost = 0;
        var required = 0;
        var sampleInputs = new List<string>();
        EquivalenceSamplingEvidence Evidence(string? detail = null) =>
            new(seed, count, attempted, compared, excluded, lost, required, required > 0 && attempted >= required, detail,
                BoundaryInputs: sampleInputs.Take(required).ToArray(),
                InputDigest: Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(sampleInputs)))),
                ParameterDomains: original.Params.Select(parameter => parameter.Name + ": " + parameter.Type.Format()).ToArray());
        EquivalenceAssessment Refused(string detail) => EquivalenceAssessment.Refused("TRULIC3006", detail)
            with { Sampling = Evidence(detail) };
        void RecordLostAttempt()
        {
            var classified = compared + excluded + lost;
            if (attempted == classified && attempted < count) attempted++;
            if (attempted > classified) lost++;
        }
        try
        {
            sampleStarted?.Invoke();
            var originalCalls = new EquivalenceCalls(originalAnalysis);
            var candidateCalls = new EquivalenceCalls(candidateAnalysis);
            var interpreter = new Interpreter(original, originalAnalysis.FunctionsByName, null, originalAnalysis,
                equivalence: true, equivalenceCalls: originalCalls);
            var generators = new List<ValueGen>();
            foreach (var parameter in original.Params)
            {
                var built = originalAnalysis.BindType(parameter.Type) is { } type
                    ? GenFor(type, originalAnalysis, 0, literals) : (Gen: null, WhyNot: "unresolved parameter type");
                if (built.Gen is null) return Refused($"equivalence sampling cannot draw `{parameter.Name}`: {built.WhyNot}");
                generators.Add(built.Gen);
            }
            var boundaries = generators.Select(EquivalenceValues).ToArray();
            if (boundaries.Any(axis => axis.Count == 0)) return Refused("equivalence sampling has an unsupported boundary domain");
            // Every boundary appears in each position before the optional cross and random fill.
            required = 1 + boundaries.Sum(axis => axis.Count);
            if (required > count) return Refused($"the {count}-case budget cannot cover {required} required boundary assignments");
            var schedule = new List<object[]> { boundaries.Select(axis => axis[0]).ToArray() };
            for (var axis = 0; axis < boundaries.Length; axis++)
            foreach (var value in boundaries[axis])
            {
                var tuple = boundaries.Select(values => values[0]).ToArray();
                tuple[axis] = value;
                schedule.Add(tuple);
            }
            long cross = 1;
            foreach (var axis in boundaries) cross = Math.Min(count + 1L, cross * axis.Count);
            if (cross + schedule.Count <= count)
            {
                for (var cell = 0; cell < cross; cell++)
                {
                    var offset = cell;
                    var tuple = new object[boundaries.Length];
                    for (var axis = 0; axis < boundaries.Length; axis++)
                    {
                        tuple[axis] = boundaries[axis][offset % boundaries[axis].Count];
                        offset /= boundaries[axis].Count;
                    }
                    schedule.Add(tuple);
                }
            }
            var random = new Random(unchecked((int)(seed ^ (seed >> 32))));
            for (; attempted < count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var budget = RecordDrawBudget;
                var tuple = attempted < schedule.Count ? schedule[attempted]
                    : generators.Select(gen => DrawValue(gen, random, interpreter, ref budget)).ToArray();
                attempted++;
                sampleInputs.Add(string.Join(", ", original.Params.Select((parameter, index) => parameter.Name + " = " + EquivalenceInputText(tuple[index]))));
                if (tuple.Any(value => value is null)) { lost++; continue; }
                var arguments = original.Params.Select((parameter, index) => (parameter.Name, Value: tuple[index]!))
                    .ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
                if (!generators.Select((gen, index) => ValidInput(gen, tuple[index]!, interpreter)).All(valid => valid))
                { excluded++; continue; }
                var left = Observe(original, originalAnalysis, originalCalls, arguments, aliasOwner);
                var right = Observe(candidate, candidateAnalysis, candidateCalls, arguments, aliasOwner);
                if (left.Kind == SubjectOutcomeKind.Unknown || right.Kind == SubjectOutcomeKind.Unknown)
                { lost++; return Refused(UnknownComparison(left, right)); }
                compared++;
                if (SameOutcome(left, right)) continue;
                var inputs = original.Params.Select(parameter =>
                    EquivalenceWitness.Literal(arguments[parameter.Name], parameter.Type, originalAnalysis)).ToArray();
                var witness = inputs.Any(input => input is null) ? FormatAssignment(arguments)
                    : EquivalenceWitness.Describe(original, originalAnalysis, arguments);
                return EquivalenceAssessment.Disproved(witness) with
                {
                    Sampling = Evidence(),
                    Arguments = arguments,
                    ArgumentsComplete = true,
                    EvidenceKind = EquivalenceEvidenceKind.DistinguishedAtInput,
                };
            }
            if (compared == 0 || lost > 0) return Refused("equivalence sampling lost inputs or compared no inputs");
            return new EquivalenceAssessment(EquivalenceVerdict.EquivalentBySampling,
                DiagnosticCode: "TRULIC3006", Cause: $"equivalent on {compared} sampled inputs; seed {seed}", Sampling: Evidence(),
                EvidenceKind: EquivalenceEvidenceKind.SampledEquivalent);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        {
            RecordLostAttempt();
            return Refused($"equivalence execution stopped: {exception.Message}")
                with
                {
                    Reason = VerificationFailureReason.OperationalResourceFailure,
                    EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
                };
        }
        catch (Exception exception)
        {
            RecordLostAttempt();
            return Refused($"equivalence sampling stopped: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static string UnknownComparison(SubjectOutcome left, SubjectOutcome right)
    {
        var details = new[] { left, right }
            .Where(outcome => outcome.Kind == SubjectOutcomeKind.Unknown && outcome.Value is not null)
            .Select(outcome => outcome.Value!.ToString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal);
        return "equivalence interpreter cannot compare: " + string.Join("; ", details);
    }

    /// <summary>
    /// Runs the original and the candidate at one input Z3 chose to tell them
    /// apart (#1049), observed as <see cref="SampleEquivalence"/> observes a
    /// drawn input. <see cref="ReplayKind.Falsified"/> means the two differ
    /// there, as Z3 says; <see cref="ReplayKind.Held"/> means they agree.
    /// An input outside a parameter's type is <see cref="ReplayKind.OutsideDomain"/>.
    /// For a variant that edits check <paramref name="editedCheck"/>, Z3
    /// compared that check's condition wherever the checks before it pass, so
    /// the two conditions are run instead, and an input the earlier checks
    /// refuse is <see cref="ReplayKind.OutsideDomain"/>.
    /// </summary>
    internal static ReplayResult ReplayEquivalence(
        FunctionDecl original, FunctionDecl candidate, ModuleAnalysis originalAnalysis, ModuleAnalysis candidateAnalysis,
        IReadOnlyDictionary<string, object> arguments, int? editedCheck, string? aliasOwner = null)
    {
        var shown = FormatAssignment(new Dictionary<string, object>(arguments, StringComparer.Ordinal));
        try
        {
            var originalCalls = new EquivalenceCalls(originalAnalysis);
            var candidateCalls = new EquivalenceCalls(candidateAnalysis);
            var interpreter = originalCalls.InterpreterFor(original);
            foreach (var parameter in original.Params)
            {
                if (!arguments.TryGetValue(parameter.Name, out var value)
                    || originalAnalysis.BindType(parameter.Type) is not { } type)
                    return new(ReplayKind.Unknown, $"no input for {parameter.Name}");
                var generator = GenFor(type, originalAnalysis, 0, []);
                if (generator.Gen is null)
                    return new(ReplayKind.Unknown, $"cannot validate the input type of {parameter.Name}");
                if (!Admits(generator.Gen, value, interpreter))
                    return new(ReplayKind.OutsideDomain, $"{parameter.Name} fails its type's checks; {shown}");
            }
            SubjectOutcome left, right;
            if (editedCheck is { } index)
            {
                var env = new Dictionary<string, object>(arguments, StringComparer.Ordinal);
                var before = originalCalls.InterpreterFor(original);
                before.Enter(original);
                foreach (var check in original.Checks.Take(index))
                    if (Condition(before, check.Condition, env) is not { Kind: SubjectOutcomeKind.Returned, Value: true })
                        return new(ReplayKind.OutsideDomain, $"an earlier check refuses {shown}");
                left = Condition(before, original.Checks[index].Condition, env);
                var after = candidateCalls.InterpreterFor(candidate);
                after.Enter(candidate);
                right = Condition(after, candidate.Checks[index].Condition, env);
            }
            else
            {
                left = Observe(original, originalAnalysis, originalCalls, arguments, aliasOwner);
                right = Observe(candidate, candidateAnalysis, candidateCalls, arguments, aliasOwner);
            }
            if (left.Kind == SubjectOutcomeKind.Unknown || right.Kind == SubjectOutcomeKind.Unknown)
                return new(ReplayKind.Unknown, $"the interpreter cannot compare them at {shown}: {left.Value}; {right.Value}");
            var leftKind = left.Value is VariantValue leftRejection
                ? RejectionKindOf(original, originalAnalysis, aliasOwner, leftRejection.Union)
                : null;
            var rightKind = right.Value is VariantValue rightRejection
                ? RejectionKindOf(candidate, candidateAnalysis, aliasOwner, rightRejection.Union)
                : null;
            var outcome = $"{shown}: the original {EquivalenceWitness.Observed(left, leftKind, aliasOwner)}, "
                + $"the variant {EquivalenceWitness.Observed(right, rightKind, aliasOwner)}";
            return SameOutcome(left, right)
                ? new(ReplayKind.Held, outcome, Original: left, Candidate: right)
                : new(ReplayKind.Falsified, outcome, Original: left, Candidate: right);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        { throw new EncoderResourceException(exception.Message); }
        catch (Exception exception)
        {
            return new(ReplayKind.Unknown, $"{exception.GetType().Name}: {exception.Message}; {shown}");
        }
    }

    /// <summary>Renders the original whole-subject outcome as a verify row,
    /// parses that row, and runs it in equivalence mode against both subjects.
    /// The row is returned only when it passes the original and fails the
    /// candidate.</summary>
    internal static string? ValidatedEquivalenceRow(
        FunctionDecl original, FunctionDecl candidate, ModuleAnalysis originalAnalysis, ModuleAnalysis candidateAnalysis,
        IReadOnlyDictionary<string, object> arguments, ReplayResult compared, string? aliasOwner)
    {
        if (compared.Original is not { } originalOutcome
            || RenderEquivalenceRow(original, originalAnalysis, arguments, originalOutcome, aliasOwner) is not { } row
            || ParseEquivalenceRow(row) is not { } assertion
            || AnalyzeEquivalenceRow(assertion, original, originalAnalysis, aliasOwner) is not { } originalRow
            || AnalyzeEquivalenceRow(assertion, candidate, candidateAnalysis, aliasOwner) is not { } candidateRow)
            return null;
        return EvaluateEquivalenceRow(originalRow.Assertion, originalRow.Function, originalRow.Analysis, aliasOwner) == true
            && EvaluateEquivalenceRow(candidateRow.Assertion, candidateRow.Function, candidateRow.Analysis, aliasOwner) == false
                ? row
                : null;
    }

    private static string? RenderEquivalenceRow(
        FunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments,
        SubjectOutcome outcome, string? aliasOwner)
    {
        var inputs = function.Params.Select(parameter => arguments.TryGetValue(parameter.Name, out var value)
            ? EquivalenceWitness.Literal(value, parameter.Type, analysis)
            : null).ToArray();
        if (inputs.Any(input => input is null)) return null;
        var tuple = "(" + string.Join(", ", inputs) + ")";
        if (outcome is { Kind: SubjectOutcomeKind.Returned } returned
            && EquivalenceWitness.Literal(returned.Value, function.ReturnType, analysis) is { } expected)
            return $"{tuple} == {expected}";
        if (outcome is not { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue rejected }) return null;
        var kind = RejectionKindOf(function, analysis, aliasOwner, rejected.Union);
        return EquivalenceWitness.SourceRejection(rejected, kind, analysis, aliasOwner) is { } spelling
            ? $"{tuple} rejects {spelling}"
            : null;
    }

    private static VerifyAssertion? ParseEquivalenceRow(string row)
    {
        try
        {
            var module = TrulicParser.Parse($$"""
                module Trulic.Internal.EquivalenceRow
                pure Subject(): Integer
                  verify "candidate" { {{row}} }
                { return 0; }
                """);
            return module.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions.Single();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static bool? EvaluateEquivalenceRow(
        VerifyAssertion assertion, FunctionDecl function, ModuleAnalysis analysis, string? aliasOwner)
    {
        if (assertion.Inputs.Count != function.Params.Count) return null;
        try
        {
            var calls = new EquivalenceCalls(analysis);
            var interpreter = calls.InterpreterFor(function);
            var arguments = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var index = 0; index < function.Params.Count; index++)
                arguments[function.Params[index].Name] = interpreter.Eval(assertion.Inputs[index], []);
            var outcome = Observe(function, analysis, calls, arguments, aliasOwner);
            if (assertion.Expected.EqualityValue is { } equality)
                return outcome.Kind == SubjectOutcomeKind.Returned
                    && Compare(outcome.Value, interpreter.Eval(equality, []), assertion.Expected.ComparisonOp);
            if (assertion.Expected.RejectsValue is not { } rejection
                || outcome is not { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue actual })
                return false;
            if (RowRejectionIdentity(function, analysis, aliasOwner, rejection) is not { } expected
                || !string.Equals(expected, actual.Union, StringComparison.Ordinal)) return false;
            if (aliasOwner is not null || RejectionForms.Resolve(rejection) is not { HasPayload: true } form)
                return true;
            var kind = RejectionKindOf(function, analysis, aliasOwner: null, actual.Union);
            var payload = PayloadExpressions(form, kind);
            return payload is not null && actual.Payload is not null && payload.Count == actual.Payload.Count
                && payload.Select((value, index) => ValueEquals(interpreter.Eval(value, []), actual.Payload[index])).All(equal => equal);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private static IReadOnlyList<AstNode>? PayloadExpressions(RejectionForm form, RejectionKind? kind)
    {
        if (form.PositionalPayload is { } positional) return positional;
        if (form.NamedPayload is not { } named || kind is null) return null;
        var byName = named.Where(field => field.Path.Count == 1)
            .ToDictionary(field => field.Path[0], field => field.Value, StringComparer.Ordinal);
        return kind.Variant.Fields.All(field => byName.ContainsKey(field.Name))
            ? kind.Variant.Fields.Select(field => byName[field.Name]).ToArray()
            : null;
    }

    private sealed record AnalyzedEquivalenceRow(
        VerifyAssertion Assertion, FunctionDecl Function, ModuleAnalysis Analysis);

    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRow(
        VerifyAssertion assertion, FunctionDecl function, ModuleAnalysis analysis, string? aliasOwner)
    {
        var module = analysis.Module;
        AstNode? owner = aliasOwner is null
            ? module.Declarations.OfType<FunctionDecl>().SingleOrDefault(candidate => ReferenceEquals(candidate, function))
            : module.Declarations.OfType<TypeAliasDecl>().SingleOrDefault(alias => alias.Name == aliasOwner);
        if (owner is null) return null;
        var baseModule = module with
        {
            Declarations = module.Declarations
                .Where(declaration => aliasOwner is null
                    || declaration is not FunctionDecl { Name: EquivalenceChecker.AliasProjectionName })
                .ToArray(),
        };
        var candidateBlock = NoncollidingEquivalenceBlock(assertion, owner, baseModule);
        var checkedModule = baseModule with
        {
            Declarations = ReplaceOwner(baseModule, owner, WithVerifyBlock(owner, candidateBlock)),
        };
        var baseScope = analysis.BuiltOver.Select(visible => visible.Name == module.Name ? baseModule : visible).ToArray();
        var checkedScope = baseScope.Select(visible => visible.Name == module.Name ? checkedModule : visible).ToArray();
        var existingErrors = SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(baseScope).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var result = SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(checkedScope);
        var candidateErrors = result.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (IntroducesDiagnostic(existingErrors, candidateErrors)) return null;

        var checkedResultModule = result.Modules.Single(visible => visible.Name == module.Name);
        AstNode checkedOwner = aliasOwner is null
            ? checkedResultModule.Declarations.OfType<FunctionDecl>().Single(candidate => candidate.Name == function.Name)
            : checkedResultModule.Declarations.OfType<TypeAliasDecl>().Single(alias => alias.Name == aliasOwner);
        var checkedAssertion = checkedOwner switch
        {
            FunctionDecl declaration => declaration.VerifyBlocks.Single(block => block.Name == candidateBlock.Name).Assertions.Single(),
            TypeAliasDecl declaration => declaration.VerifyBlocks.Single(block => block.Name == candidateBlock.Name).Assertions.Single(),
            _ => throw new InvalidOperationException(),
        };
        var evaluationModules = result.Modules.ToArray();
        FunctionDecl checkedFunction;
        if (aliasOwner is null)
        {
            checkedFunction = (FunctionDecl)checkedOwner;
        }
        else
        {
            checkedFunction = function;
            var evaluationModule = checkedResultModule with
            {
                Declarations = checkedResultModule.Declarations.Concat([function]).ToArray(),
            };
            evaluationModules = evaluationModules.Select(visible => visible.Name == module.Name ? evaluationModule : visible).ToArray();
            checkedResultModule = evaluationModule;
        }
        return new(checkedAssertion, checkedFunction, ModuleAnalysis.Build(checkedResultModule, evaluationModules));
    }

    private static VerifyBlock NoncollidingEquivalenceBlock(
        VerifyAssertion assertion, AstNode owner, ModuleDecl module)
    {
        var existing = VerifyLabelAnalyzer.Analyze(module);
        for (var suffix = 1; ; suffix++)
        {
            var block = new VerifyBlock($"equivalence candidate {suffix}", [assertion], [], assertion.Location);
            var candidate = module with
            {
                Declarations = ReplaceOwner(module, owner, WithVerifyBlock(owner, block)),
            };
            if (!IntroducesDiagnostic(existing, VerifyLabelAnalyzer.Analyze(candidate)))
                return block;
        }
    }

    private static AstNode WithVerifyBlock(AstNode owner, VerifyBlock block) => owner switch
    {
        FunctionDecl declaration => declaration with
            { VerifyBlocks = declaration.VerifyBlocks.Concat([block]).ToArray() },
        TypeAliasDecl declaration => declaration with
            { VerifyBlocks = declaration.VerifyBlocks.Concat([block]).ToArray() },
        _ => throw new InvalidOperationException("an equivalence row owner must be a function or alias"),
    };

    private static AstNode[] ReplaceOwner(ModuleDecl module, AstNode owner, AstNode replacement) =>
        module.Declarations.Select(declaration => ReferenceEquals(declaration, owner) ? replacement : declaration).ToArray();

    private static bool IntroducesDiagnostic(
        IReadOnlyList<Diagnostic> existing, IReadOnlyList<Diagnostic> candidate)
    {
        var counts = existing
            .GroupBy(diagnostic => (diagnostic.Code, diagnostic.Message, diagnostic.Location))
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var diagnostic in candidate)
        {
            var key = (diagnostic.Code, diagnostic.Message, diagnostic.Location);
            if (!counts.TryGetValue(key, out var count) || count == 0) return true;
            counts[key] = count - 1;
        }
        return false;
    }

    internal static RejectionKind? RejectionKindOf(
        FunctionDecl function, ModuleAnalysis analysis, string? aliasOwner, string identity)
    {
        if (aliasOwner is null)
            return RejectionChannels.Of(function, analysis.RejectionDomains).Kinds
                .FirstOrDefault(kind => string.Equals(kind.Identity, identity, StringComparison.Ordinal));
        var declaring = DeclaringModuleOf(function, analysis);
        if (declaring.Declarations.OfType<TypeAliasDecl>().SingleOrDefault(alias => alias.Name == aliasOwner) is not { } owner)
            return null;
        var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
        return AliasRejectionKinds.ChainOf(owner, declaring, analysis)
            .SelectMany(pair => pair.Alias.Checks.Select(check =>
                AliasRejectionKinds.KindOf(check, pair.Module, pair.Alias, scope)))
            .OfType<RejectionKind>()
            .FirstOrDefault(kind => string.Equals(kind.Identity, identity, StringComparison.Ordinal));
    }

    private static string? RowRejectionIdentity(
        FunctionDecl function, ModuleAnalysis analysis, string? aliasOwner, AstNode rejection)
    {
        var declaring = DeclaringModuleOf(function, analysis);
        var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
        // A function's row names a member of the function's clause: the head
        // is judged by the one owner of that judgment, so a bare row resolves
        // in the clause's channels and a qualified one by its owner pair.
        if (aliasOwner is null)
            return RejectionForms.Resolve(rejection) is { } form
                && RejectionHeads.Judge(form, RejectionChannels.Of(function, scope.Domains), scope)
                    is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
                ? kind.Identity
                : null;
        if (declaring.Declarations.OfType<TypeAliasDecl>().SingleOrDefault(alias => alias.Name == aliasOwner) is not { } owner)
            return null;
        return AliasRejectionKinds.RowIdentity(rejection, AliasRejectionKinds.ChainOf(owner, declaring, analysis), scope);
    }

    private static ModuleDecl DeclaringModuleOf(FunctionDecl function, ModuleAnalysis analysis) =>
        analysis.VisibleModules.FirstOrDefault(module =>
            module.Declarations.OfType<FunctionDecl>().Any(candidate => ReferenceEquals(candidate, function)))
        ?? analysis.Module;

    internal static bool AdmitsEquivalenceInput(
        FunctionDecl context, TypeRef type, object value, ModuleAnalysis analysis)
    {
        if (analysis.BindType(type) is not { } bound) return false;
        var generator = GenFor(bound, analysis, 0, []);
        if (generator.Gen is null) return false;
        var interpreter = new Interpreter(context, analysis.FunctionsByName, null, analysis,
            equivalence: true, equivalenceCalls: new EquivalenceCalls(analysis));
        return Admits(generator.Gen, value, interpreter);
    }

    private static SubjectOutcome Condition(Interpreter interpreter, AstNode condition, Dictionary<string, object> env)
    {
        try { return new(SubjectOutcomeKind.Returned, interpreter.Eval(condition, env)); }
        catch (Exception exception) { return FailedObservation(exception); }
    }

    private static bool ValidInput(ValueGen gen, object value, Interpreter interpreter) => gen switch
    {
        ScalarGen scalar => interpreter.ChecksHold(scalar.AliasChecks, ValueEnv(value)),
        FiniteGen finite => interpreter.ChecksHold(finite.Checks, ValueEnv(value)),
        RecordGen record when value is RecordValue drawn =>
            record.Fields.All(field => ValidInput(field.Gen, drawn.Fields[field.Name], interpreter))
            && interpreter.ChecksHold(record.Checks, Interpreter.RecordEnv(drawn))
            && interpreter.ChecksHold(record.AliasChecks, ValueEnv(value)),
        _ => false,
    };

    internal enum SubjectOutcomeKind { Returned, Rejected, Faulted, Unknown }
    internal readonly record struct SubjectOutcome(SubjectOutcomeKind Kind, object Value);

    private static bool SameOutcome(SubjectOutcome left, SubjectOutcome right) =>
        left.Kind == right.Kind && ValueEquals(left.Value, right.Value);

    private static SubjectOutcome Observe(FunctionDecl function, ModuleAnalysis analysis,
        EquivalenceCalls calls, IReadOnlyDictionary<string, object> arguments, string? aliasOwner)
    {
        var interpreter = new Interpreter(function, analysis.FunctionsByName, null, analysis, equivalence: true, equivalenceCalls: calls);
        var env = new Dictionary<string, object>(arguments, StringComparer.Ordinal);
        try
        {
            interpreter.Enter(function);
            Interpreter.RequireChecksPass(function, env, interpreter);
            return new(SubjectOutcomeKind.Returned, interpreter.EvalBlock(function.Body
                ?? throw new InterpreterUnknownException("bodyless function"), env));
        }
        catch (SampleRejectedException rejected)
        {
            try
            {
                if (RejectionForms.Resolve(rejected.Check.RejectsExpr) is not { } form)
                    return new(SubjectOutcomeKind.Unknown, "unresolved rejection");
                var declaring = analysis.VisibleModules.FirstOrDefault(module =>
                    module.Declarations.OfType<FunctionDecl>().Any(function => ReferenceEquals(function, rejected.Owner))) ?? analysis.Module;
                var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
                RejectionKind? kind;
                if (aliasOwner is not null && ReferenceEquals(rejected.Owner, function)
                    && declaring.Declarations.OfType<TypeAliasDecl>().SingleOrDefault(alias => alias.Name == aliasOwner) is { } alias)
                    kind = AliasRejectionKinds.KindOf(rejected.Check, declaring.Name, alias, scope);
                else
                    // The head is judged by the one owner of that judgment, in
                    // the scope of the module that writes it.
                    kind = RejectionHeads.Judge(form, RejectionChannels.Of(rejected.Owner, scope.Domains), scope)
                        is { Verdict: HeadVerdict.Resolved, Kind: { } resolved } ? resolved : null;
                if (kind is null) return new(SubjectOutcomeKind.Unknown, "ambiguous rejection identity");
                var payload = RejectionForms.PayloadOf(form, kind);
                if (payload is null) return new(SubjectOutcomeKind.Unknown, "unreadable rejection payload");
                var payloadInterpreter = calls.InterpreterFor(rejected.Owner);
                return new(SubjectOutcomeKind.Rejected, new VariantValue(
                    kind.Identity, form.Variant,
                    payload.Select(value => payloadInterpreter.Eval(value, new Dictionary<string, object>(rejected.Arguments, StringComparer.Ordinal))).ToArray()));
            }
            catch (Exception exception) { return FailedObservation(exception); }
        }
        catch (Exception exception)
        {
            return FailedObservation(exception);
        }
    }

    private static SubjectOutcome FailedObservation(Exception exception)
    {
        if (exception is OperationCanceledException) throw exception;
        if (OperationalReason(exception) is not null) throw new EncoderResourceException(exception.Message);
        return DefectOf(exception) is { } defect
            ? new(SubjectOutcomeKind.Faulted, defect.ToString())
            : new(SubjectOutcomeKind.Unknown, exception.Message);
    }
}
