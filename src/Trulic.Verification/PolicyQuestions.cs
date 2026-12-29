using System.Collections.Immutable;
using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Verification.DecisionPolicy;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed class PolicyQuestions(VerifyRun run, string revision)
{
    private const int PerModule = 24;
    private const int PerRule = 6;
    private const int MaxRows = 64;
    private const int MaxSites = 8;
    private const int MaxSeeds = 8;
    private readonly Lazy<CoreEvaluator> _evaluator = new(() => CoreEvaluator.BuildLazy(
        run.Analysis!.Hir, run.ModulePaths, run.Config, new CoreEvaluationBudget(20_000)));
    private readonly Lazy<DecisionExamples> _examples = new(() => new(run.Analysis!));

    internal IReadOnlyList<DocPolicyQuestion> For(BoundModule module, DocModule page, DocRedaction redaction)
    {
        var questions = new List<DocPolicyQuestion>();
        var slots = PerModule;
        var examples = DocVerifyHost.Of(page).SelectMany(h => h.Verifications).SelectMany(b => b.Assertions)
            .Select(a => a.Example).OfType<DocExampleEvidence>().ToLookup(e => (e.Line, e.Column));
        foreach (var declaration in module.Declarations)
        {
            if (slots == 0) break;
            if (declaration is not (BoundFunctionDecl { Kind: FunctionKind.Pure } or BoundRecordDecl { Transitions: not null }
                or BoundUnionDecl { Transitions: not null })) continue;
            if (redaction.Restricts(module, declaration) || redaction.ProtectsGeneratedInputs(module, declaration)) continue;
            var target = page.DeclarationLinks.Select(link => link.Target).FirstOrDefault(t =>
                t.Name == declaration.Name && (declaration is BoundFunctionDecl ? t.Kind == "function" : t.Kind is "entity" or "shape" or "union"));
            if (target is null) continue;
            if (declaration is BoundFunctionDecl function)
            {
                Review(function.Parameters, function.Verify, function.Checks.Cast<BoundNode>().Concat(
                    function.Body is null ? [] : [function.Body]), null, null);
                continue;
            }
            var block = declaration is BoundRecordDecl record ? record.Transitions! : ((BoundUnionDecl)declaration).Transitions!;
            if (block.Decorating || !block.CapabilitiesInForce.IsEmpty) continue;
            foreach (var entry in block.Entries.Where(e => !e.IsCreation))
                Review(entry.Parameters, block.Verify, entry.Arrows.SelectMany(a => a.Checks).Concat(entry.Clauses?.Checks ?? []), block, entry);

            void Review(ImmutableArray<BoundParameter> parameters, ImmutableArray<BoundVerify> blocks,
                IEnumerable<BoundNode> roots, BoundTransitions? machine, BoundTransitionEntry? entry)
            {
                if (slots == 0 || parameters.IsEmpty || blocks.IsEmpty) return;
                var sites = roots.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundBinary>()
                    .Where(b => b.Operator is "==" or "!=" or ">" or ">=" or "<" or "<=")
                    .SelectMany(b => Sites(b, parameters)).Distinct().Take(MaxSites).ToArray();
                if (sites.Length == 0) return;
                var index = machine?.Entries.IndexOf(entry!);
                var rows = blocks.SelectMany(b => b.Rows).Where(r => !r.ContinuesHistory && !r.IsLaw &&
                    (machine is null || r.Query is null && !r.IsFactSequence && machine.IndexCalledBy(r, fallback: false) == index))
                    .Take(MaxRows + 1).ToArray();
                if (rows.Length is 0 or > MaxRows) return;
                try
                {
                    var rule = new Rule(_evaluator.Value, target, parameters, machine, entry);
                    var cases = rule.Probe(rows, sites, Math.Min(slots, PerRule), revision, _examples.Value, examples);
                    slots -= cases.Count;
                    questions.AddRange(cases.Where(q => !rule.Answered.Contains(q.Id)));
                }
                catch (Exception ex) when (Unavailable(ex)) { }
            }
        }
        return questions;
    }

    private sealed record Site(BoundBinary Comparison, int Index, bool Left, string? Field);

    private static IEnumerable<Site> Sites(BoundBinary comparison, ImmutableArray<BoundParameter> parameters)
    {
        foreach (var left in new[] { true, false })
        {
            if (HirBinder.Unwrap(left ? comparison.Left : comparison.Right) is not BoundParameterReference parameter) continue;
            var other = HirBinder.Unwrap(left ? comparison.Right : comparison.Left);
            if (other is not (BoundLiteral or BoundFieldReference or BoundConstReference or BoundParameterReference
                or BoundUnary { Operator: "-", Operand: BoundLiteral })) continue;
            for (var i = 0; i < parameters.Length; i++)
                if (parameters[i].Name == parameter.Name && (other is not BoundParameterReference reference || reference.Name != parameter.Name))
                {
                    yield return new(comparison, i, left, (other as BoundFieldReference)?.Name);
                    break;
                }
        }
    }

    private sealed record Seed(BoundVerifyRow Row, object? State, object?[] Arguments, string[] Written);

    private sealed class Rule(CoreEvaluator evaluator, DocDeclarationTarget target, ImmutableArray<BoundParameter> parameters,
        BoundTransitions? block, BoundTransitionEntry? entry)
    {
        private readonly CoreProgramModule _module = evaluator.Program.Module(target.Module)!;
        private readonly string? _command = entry is null ? null : TransitionCoverage.CommandKey(block!, entry);
        private readonly string _signature = Digest(new { target.Module, target.Kind, target.Name, Command = entry?.Name,
            Types = parameters.Select(p => p.Type.Spelling) });
        internal HashSet<string> Answered { get; } = [];

        private string Identity(object? state, object?[] args) =>
            Digest(new { Rule = _signature, State = DecisionEvidence.ScenarioValue(state), Arguments = args.Select(DecisionEvidence.ScenarioValue) });

        private CoreInterpreter.MachineInfo Machine => evaluator.History.MachineOf(_module, target.Name, null);

        private readonly Dictionary<CoreOrigin, (object? Left, object? Right)> _comparisons = [];

        private object? Replay(Seed seed, object?[] arguments)
        {
            _comparisons.Clear();
            evaluator.History.Compared = (module, node, left, right) =>
            {
                if (module == _module) _comparisons[node.Origin] = (left, right);
            };
            try
            {
                return entry is null ? evaluator.Call(target.Module, target.Name, arguments)
                    : evaluator.History.Step(Machine, block!.Entries.IndexOf(entry), seed.State, arguments, false);
            }
            finally { evaluator.History.Compared = null; }
        }

        private Seed? Read(BoundVerifyRow row)
        {
            evaluator.BeginRun();
            if (CoreInterpreter.ConcreteRow(_module, row) is not { } core)
                return null;
            if (entry is null)
            {
                var values = evaluator.RowInputs(target.Module, core);
                if (values.Count != parameters.Length) return null;
                return new(row, null, [.. values.Select(v => v.Value)], [.. values.Select(v =>
                    SyntaxSpelling.Spell(row.Inputs.Single(i => i.Slot?.Name == v.Slot.Name).WrittenValue))]);
            }
            if (row.Inputs.Length != 1 || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call ||
                call.Arguments.Length != parameters.Length + 1 || row.CallArgumentNames.Any(n => n is not null)) return null;
            var inputs = evaluator.History.CommandInputs(Machine, core);
            if (inputs.Length != call.Arguments.Length) return null;
            return new(row, inputs[0], inputs[1..], [.. call.Arguments.Select(a => SyntaxSpelling.Spell(a.Syntax))]);
        }

        internal List<DocPolicyQuestion> Probe(BoundVerifyRow[] rows, Site[] sites, int budget, string revision, DecisionExamples examples,
            ILookup<(int Line, int Column), DocExampleEvidence> evidence)
        {
            var seeds = new List<Seed>();
            foreach (var row in rows)
            {
                // Without all the explicit inputs a new question could repeat an answered case.
                if (Read(row) is not { } seed) return [];
                if (Answered.Add(Identity(seed.State, seed.Arguments))) seeds.Add(seed);
            }
            var questions = new List<DocPolicyQuestion>();
            var seen = new HashSet<string>();
            foreach (var seed in seeds.Take(MaxSeeds))
            {
                var source = seed.Row.Location;
                if (evidence[(source.Line, source.Column)].SingleOrDefault() is not { Reference.Protected: not true } example) continue;
                evaluator.BeginRun();
                try { Replay(seed, seed.Arguments); }
                catch (Exception ex) when (Unavailable(ex)) { continue; }
                var comparisons = new Dictionary<CoreOrigin, (object? Left, object? Right)>(_comparisons);
                foreach (var site in sites)
                {
                    var origin = CoreOrigin.Of(site.Comparison);
                    if (!comparisons.TryGetValue(origin, out var pair)) continue;
                    var parameter = parameters[site.Index];
                    var threshold = Scalar(site.Left ? pair.Right : pair.Left);
                    if (parameter.Type.Type is not { } type || threshold is not (long or decimal or Rational))
                        continue;
                    var kind = evaluator.History.BuiltInNameOf(type, _module.Analysis);
                    if (kind is not ("Integer" or "Decimal" or "Rational")) continue;
                    // A plain literal could select a different overload from a typed constant in the original row.
                    if (entry is not null && block!.Entries.Count(e => e.Name == entry.Name && e.Parameters.Length == parameters.Length) > 1
                        && type.Identity is not BoundTypeIdentity.BuiltIn { Name: "Integer" or "Decimal" }) continue;
                    var limit = CoreInterpreter.ToRational(threshold, null);
                    var unit = kind == "Integer" ? new Rational(1) : new Rational(1, 100);
                    var first = DecisionPolicyFunctions.FirstOffset(site.Comparison.Operator);
                    Rational[] probes = [limit + first * unit, -unit, 0, unit, limit, limit + unit, limit - unit];
                    foreach (var amount in probes.Distinct())
                    {
                        DocPolicyQuestion? question;
                        try { question = TryQuestion(seed, site, amount, limit, type, kind, example.Reference, revision, examples, seen); }
                        catch (Exception ex) when (Unavailable(ex)) { continue; }
                        if (question is null) continue;
                        questions.Add(question);
                        if (questions.Count == budget) return questions;
                    }
                }
            }
            return questions;
        }

        private DocPolicyQuestion? TryQuestion(Seed seed, Site site, Rational amount, Rational limit, BoundType type,
            string kind, DocEvidenceReference example, string revision, DecisionExamples examples, HashSet<string> seen)
        {
            evaluator.BeginRun();
            object raw = kind switch
            {
                "Integer" => (object)amount.ToIntegerExact(),
                "Decimal" => (object)amount.ToDecimalExact(),
                _ => amount,
            };
            CoreNode owner = entry is null ? evaluator.Program.Function(target.Module, target.Name)!.Core : Machine.Core;
            if (!evaluator.TryLand(type, raw, _module, owner, out var landed)) return null;
            var args = (object?[])seed.Arguments.Clone();
            args[site.Index] = landed;
            var id = Identity(seed.State, args);
            if (seen.Contains(id)) return null;
            var result = Replay(seed, args);
            if (!_comparisons.ContainsKey(CoreOrigin.Of(site.Comparison)) || Observe(result, block) is not { } outcome)
                return null;

            var written = (string[])seed.Written.Clone();
            var number = Show(amount, kind);
            written[site.Index + (entry is null ? 0 : 1)] = number;
            var name = entry?.Name ?? target.Name;
            var input = $"{name}({string.Join(", ", written)})";
            var at = site.Comparison.Location;
            if (examples.Hides(target.Module, at, input, outcome.Value, outcome.Exit == DocExecution.Rejected, generated: true))
                return null;
            var condition = site.Field is null ? "" : $" when {site.Field} is {Show(limit, kind)}";
            var parameter = parameters[site.Index].Name;
            var question = entry is not null
                ? $"Should {_command} accept {number} on {written[0]}{condition}?"
                : amount < 0
                    ? $"Should {name} return a value when {parameter} is {number}?"
                    : $"What should {name} do when {parameter} is {number}?";
            seen.Add(id);
            return new(id, target, _command, new(target.Module, at.Line, at.Column),
                example, revision, question, input, outcome.Exit, outcome.Value);
        }
    }

    private static object? Scalar(object? value)
    {
        while (value is EvaluatedAlias alias) value = alias.Value;
        return value;
    }

    private static string Show(Rational value, string kind) => kind == "Integer" ? value.ToString()
        : value.ToDecimalExact().ToString("0.00##########################", CultureInfo.InvariantCulture);

    private static (DocExecution Exit, string Value)? Observe(object? result, BoundTransitions? block)
    {
        var exit = DocExecution.Returned;
        if (result is Result<object?, object?> call)
        {
            if (call.IsError) exit = DocExecution.Rejected;
            result = call.IsOk ? call.Value : call.Error;
        }
        if (result is DomainOutcome<object?> emitted) result = emitted.Result;
        if (result is EvaluatedTransitionRejection rejection) result = rejection.RejectedError;
        if (result is EvaluatedRejectionUnion union) result = union.Kind;
        if (result is EvaluatedRecord record && block?.TargetField is { } field) result = record.Field(field);
        return Scalar(result) switch
        {
            EvaluatedEnum member => (exit, $"{member.Declaration.Split('.').Last()}.{member.Member}"),
            EvaluatedCase variant => (exit, $"{variant.Owner.Split('.').Last()}.{variant.CaseName}"),
            EvaluatedInlineRejection error => (exit, $"{error.Owner.Split('.').Last()}.{error.Variant}"),
            bool flag => (exit, flag ? "true" : "false"),
            long or decimal or Rational => (exit, TrulicRender.DescribeNested(Scalar(result))!),
            _ => null,
        };
    }

    // Advisory replay omits an unavailable result, including a refusal or a fault in an untested branch.
    private static bool Unavailable(Exception exception) => exception is not (OperationCanceledException or OutOfMemoryException);
}
