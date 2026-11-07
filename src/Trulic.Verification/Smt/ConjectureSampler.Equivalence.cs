using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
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
        IReadOnlyList<LiteralExpr> literals, ulong seed, int count, CancellationToken cancellationToken)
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
        try
        {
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
                var left = Observe(original, originalAnalysis, originalCalls, arguments);
                var right = Observe(candidate, candidateAnalysis, candidateCalls, arguments);
                if (left.Kind == ObservationKind.Unknown || right.Kind == ObservationKind.Unknown)
                { lost++; return Refused($"equivalence interpreter cannot compare: {left.Value}; {right.Value}"); }
                compared++;
                if (left.Kind == right.Kind && ValueEquals(left.Value, right.Value)) continue;
                var inputs = original.Params.Select(parameter =>
                    EquivalenceWitness.Literal(arguments[parameter.Name], parameter.Type, originalAnalysis)).ToArray();
                var witness = inputs.Any(input => input is null) ? FormatAssignment(arguments)
                    : EquivalenceWitness.Describe(original, originalAnalysis, arguments);
                var row = inputs.Any(input => input is null) ? null : "(" + string.Join(", ", inputs) + ") == ___";
                return EquivalenceAssessment.Disproved(witness, row) with { Sampling = Evidence() };
            }
            if (compared == 0 || lost > 0) return Refused("equivalence sampling lost inputs or compared no inputs");
            return new EquivalenceAssessment(EquivalenceVerdict.EquivalentBySampling,
                DiagnosticCode: "TRULIC3006", Cause: $"equivalent on {compared} sampled inputs; seed {seed}", Sampling: Evidence());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        {
            lost++;
            return Refused($"equivalence execution stopped: {exception.Message}")
                with { Reason = VerificationFailureReason.OperationalResourceFailure };
        }
        catch (Exception exception)
        {
            lost++;
            return Refused($"equivalence sampling stopped: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Runs the original and the candidate at one input Z3 chose to tell them
    /// apart (#1049), observed as <see cref="SampleEquivalence"/> observes a
    /// drawn input. <see cref="ReplayKind.Falsified"/> means the two differ
    /// there, as Z3 says; <see cref="ReplayKind.Held"/> means they agree.
    /// For a variant that edits check <paramref name="editedCheck"/>, Z3
    /// compared that check's condition wherever the checks before it pass, so
    /// the two conditions are run instead, and an input the earlier checks
    /// refuse is <see cref="ReplayKind.OutsideDomain"/>.
    /// </summary>
    internal static ReplayResult ReplayEquivalence(
        FunctionDecl original, FunctionDecl candidate, ModuleAnalysis originalAnalysis, ModuleAnalysis candidateAnalysis,
        IReadOnlyDictionary<string, object> arguments, int? editedCheck)
    {
        var shown = FormatAssignment(new Dictionary<string, object>(arguments, StringComparer.Ordinal));
        try
        {
            var originalCalls = new EquivalenceCalls(originalAnalysis);
            var candidateCalls = new EquivalenceCalls(candidateAnalysis);
            if (original.Params.Any(parameter => UsesFractional(parameter.Type, originalAnalysis)))
            {
                var interpreter = originalCalls.InterpreterFor(original);
                foreach (var parameter in original.Params)
                {
                    if (!arguments.TryGetValue(parameter.Name, out var value)
                        || originalAnalysis.BindType(parameter.Type) is not { } type)
                        return new(ReplayKind.Unknown, $"no exact input for {parameter.Name}");
                    var generator = GenFor(type, originalAnalysis, 0, []);
                    if (generator.Gen is null)
                        return new(ReplayKind.Unknown, $"cannot validate the input type of {parameter.Name}");
                    if (!ValidInput(generator.Gen, value, interpreter))
                        return new(ReplayKind.OutsideDomain, $"{parameter.Name} fails its type's checks; {shown}");
                }
            }
            Observation left, right;
            if (editedCheck is { } index)
            {
                var env = new Dictionary<string, object>(arguments, StringComparer.Ordinal);
                var before = originalCalls.InterpreterFor(original);
                before.Enter(original);
                foreach (var check in original.Checks.Take(index))
                    if (Condition(before, check.Condition, env) is not { Kind: ObservationKind.Returned, Value: true })
                        return new(ReplayKind.OutsideDomain, $"an earlier check refuses {shown}");
                left = Condition(before, original.Checks[index].Condition, env);
                var after = candidateCalls.InterpreterFor(candidate);
                after.Enter(candidate);
                right = Condition(after, candidate.Checks[index].Condition, env);
            }
            else
            {
                left = Observe(original, originalAnalysis, originalCalls, arguments);
                right = Observe(candidate, candidateAnalysis, candidateCalls, arguments);
            }
            if (left.Kind == ObservationKind.Unknown || right.Kind == ObservationKind.Unknown)
                return new(ReplayKind.Unknown, $"the interpreter cannot compare them at {shown}: {left.Value}; {right.Value}");
            var outcome = $"{shown}: the original {Observed(left)}, the variant {Observed(right)}";
            return left.Kind == right.Kind && ValueEquals(left.Value, right.Value)
                ? new(ReplayKind.Held, outcome)
                : new(ReplayKind.Falsified, outcome);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        { throw new EncoderResourceException(exception.Message); }
        catch (Exception exception)
        {
            return new(ReplayKind.Unknown, $"{exception.GetType().Name}: {exception.Message}; {shown}");
        }
    }

    private static Observation Condition(Interpreter interpreter, AstNode condition, Dictionary<string, object> env)
    {
        try { return new(ObservationKind.Returned, interpreter.Eval(condition, env)); }
        catch (Exception exception) { return FailedObservation(exception); }
    }

    private static string Observed(Observation observation) => observation.Kind switch
    {
        ObservationKind.Returned => $"returns {Show(observation.Value)}",
        ObservationKind.Rejected => $"rejects with {Show(observation.Value)}",
        _ => $"stops on {Show(observation.Value)}",
    };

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

    private enum ObservationKind { Returned, Rejected, Faulted, Unknown }
    private readonly record struct Observation(ObservationKind Kind, object Value);

    private static Observation Observe(FunctionDecl function, ModuleAnalysis analysis,
        EquivalenceCalls calls, IReadOnlyDictionary<string, object> arguments)
    {
        var interpreter = new Interpreter(function, analysis.FunctionsByName, null, analysis, equivalence: true, equivalenceCalls: calls);
        var env = new Dictionary<string, object>(arguments, StringComparer.Ordinal);
        try
        {
            interpreter.Enter(function);
            Interpreter.RequireChecksPass(function, env, interpreter);
            return new(ObservationKind.Returned, interpreter.EvalBlock(function.Body
                ?? throw new InterpreterUnknownException("bodyless function"), env));
        }
        catch (SampleRejectedException rejected)
        {
            try
            {
                if (RejectionForms.Resolve(rejected.Check.RejectsExpr) is not { } form)
                    return new(ObservationKind.Unknown, "unresolved rejection");
                var declaring = analysis.VisibleModules.FirstOrDefault(module =>
                    module.Declarations.OfType<FunctionDecl>().Any(function => ReferenceEquals(function, rejected.Owner))) ?? analysis.Module;
                var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
                var written = form.Owner is null ? null : RejectionForms.WrittenOwner(form, scope);
                var kinds = RejectionChannels.Of(rejected.Owner, scope.Domains).Kinds
                    .Where(kind => kind.Variant.Name == form.Variant && (form.Owner is null || written is not null && kind.Group.SameAs(written))).ToArray();
                if (kinds.Length != 1) return new(ObservationKind.Unknown, "ambiguous rejection identity");
                var payload = form.PositionalPayload ?? (form.NamedPayload is { } named
                    ? kinds[0].Variant.Fields.Select(field => named.Single(value => value.Path.Count == 1 && value.Path[0] == field.Name).Value).ToArray() : []);
                var payloadInterpreter = calls.InterpreterFor(rejected.Owner);
                return new(ObservationKind.Rejected, new VariantValue(
                    kinds[0].Identity, form.Variant,
                    payload.Select(value => payloadInterpreter.Eval(value, new Dictionary<string, object>(rejected.Arguments, StringComparer.Ordinal))).ToArray()));
            }
            catch (Exception exception) { return FailedObservation(exception); }
        }
        catch (Exception exception)
        {
            return FailedObservation(exception);
        }
    }

    private static Observation FailedObservation(Exception exception)
    {
        if (exception is OperationCanceledException) throw exception;
        if (OperationalReason(exception) is not null) throw new EncoderResourceException(exception.Message);
        return DefectOf(exception) is { } defect
            ? new(ObservationKind.Faulted, defect.ToString())
            : new(ObservationKind.Unknown, exception.Message);
    }
}
