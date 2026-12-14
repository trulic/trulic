using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Coverage;

public static class CallerRows
{
    public static string Summary(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(modules);
        var mix = fn.Mix;
        var parts = new List<string> { Count(mix.Outcomes, "outcome", "outcomes") };
        if (mix.ByExample > 0)
        {
            var example = $"{mix.ByExample} by example";
            if (mix.ThroughCallers > 0)
            {
                var labels = fn.Outcomes
                    .SelectMany(o => o.ThroughCallers)
                    .Select(row => Label(modules, row))
                    .Distinct(StringComparer.Ordinal);
                example += $" ({mix.ThroughCallers} through callers: {string.Join(", ", labels)})";
            }
            parts.Add(example);
        }
        if (mix.ByProofOnly > 0) parts.Add($"{mix.ByProofOnly} by proof only");
        if (mix.SampledOnly > 0) parts.Add($"{mix.SampledOnly} sampled only");
        if (mix.UnverifiedOnly > 0) parts.Add($"{mix.UnverifiedOnly} unverified only");
        if (mix.Dead > 0) parts.Add($"{mix.Dead} dead");
        if (mix.None > 0) parts.Add($"{mix.None} untaken");
        return string.Join(" · ", parts);
    }

    public static IReadOnlyList<string> Quotes(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null) => QuotesCore(fn, modules, config, null, null, null, null);

    private static List<string> QuotesCore(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config, RejectionScope? scope,
        HashSet<string>? sharedRedacting, CallSiteSecrets? sharedSecrets,
        Dictionary<ModuleDecl, BoundModule>? hirCache)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(modules);
        var credited = new Dictionary<VerificationResult, HashSet<OutcomeKey>>(ReferenceEqualityComparer.Instance);
        foreach (var outcome in fn.Outcomes)
            foreach (var row in outcome.ThroughCallers)
            {
                if (!credited.TryGetValue(row, out var keys)) credited[row] = keys = [];
                keys.Add(outcome.Key);
            }
        var decl = FunctionOf(modules, fn.Target);
        var straightPrivate = decl is { Visibility: Visibility.Private }
            && !fn.Outcomes.Any() && !decl.VerifyBlocks.Any(b => b.Assertions.Count > 0);
        if (credited.Count == 0 && !straightPrivate) return [];
        var owner = modules.FirstOrDefault(m => m.Name == fn.ModuleName);
        var channels = decl is not null && owner is not null
            ? RejectionChannels.Of(decl, (scope ?? RejectionScope.For(owner, modules.ToList())).Domains).Kinds
            : Array.Empty<RejectionKind>();
        var name = fn.Target[(fn.Target.LastIndexOf('.') + 1)..];
        var redacting = sharedRedacting ?? DocRedaction.CollectRedactingTagNames(modules);
        var secrets = sharedSecrets ?? new CallSiteSecrets(modules, redacting);
        var secretResult = decl is not null && DocRedaction.ShouldRedact(decl.ReturnTags, redacting);
        var quotes = new List<string>();
        foreach (var (row, calls) in fn.Runs)
        {
            var ordinary = credited.TryGetValue(row, out var keys);
            if (!ordinary && (!straightPrivate || row.State != VerificationState.Verified || row.TargetFunction == fn.Target)) continue;
            var subjects = ordinary ? null : TrulicCoverage.SubjectCalls(row);
            var via = $"via {Label(modules, row)}" + (RowText(modules, row, secrets, hirCache) is { } text ? $": {text}" : "");
            var recorded = row.Calls ?? [];
            var held = secrets.Of(row);
            foreach (var (call, took) in calls)
            {
                if (call.Exit is null) continue;
                var at = IndexOf(recorded, call);
                if (ordinary ? !took.Overlaps(keys!)
                    : at < 0 || !subjects![at] || call.Function != fn.Target || call.Exit == CallExit.Threw) continue;
                var secretArguments = at < 0 ? null : held[at];
                var arguments = call.Arguments.Select((argument, i) =>
                    secretArguments is null || secretArguments.Contains(i) || secrets.TaggedFields.Renders(argument)
                        ? DocRedaction.Placeholder
                        : argument);
                var gave = secretResult && call.Exit == CallExit.Returned
                    || call.Result is { } result && secrets.TaggedFields.Renders(result)
                    ? DocRedaction.Placeholder
                    : Gave(call, channels, modules, config);
                var quote = $"{name}({string.Join(", ", arguments)}) → {gave} ({via})";
                if (!quotes.Contains(quote, StringComparer.Ordinal)) quotes.Add(quote);
            }
        }
        return quotes;
    }

    public static IReadOnlyDictionary<string, DocCallerCredit> DocCredit(
        VerifyRun run,
        IReadOnlyList<FunctionCoverage>? precomputedCoverage = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        var credit = new Dictionary<string, DocCallerCredit>(StringComparer.Ordinal);
        var coverage = precomputedCoverage ?? TrulicCoverage.Compute(run);
        var measured = OutcomeObligationRule.PrivateRejectionObligations(run.Modules, coverage, run.Config);
        var scopes = run.Modules.GroupBy(m => m.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => RejectionScope.For(g.First(), run.Modules.ToList()), StringComparer.Ordinal);
        var redacting = DocRedaction.CollectRedactingTagNames(run.Modules);
        var secrets = new CallSiteSecrets(run.Modules, redacting);
        var hirCache = new Dictionary<ModuleDecl, BoundModule>(ReferenceEqualityComparer.Instance);
        foreach (var fn in coverage)
        {
            var quotes = QuotesCore(fn, run.Modules, run.Config, scopes.GetValueOrDefault(fn.ModuleName), redacting, secrets, hirCache);
            measured.TryGetValue(fn.Target, out var obligations);
            if (quotes.Count > 0 || obligations is not null)
                credit[fn.Target] = new DocCallerCredit(Summary(fn, run.Modules), quotes) { Obligations = obligations };
        }
        return credit;
    }

    public static string Label(IReadOnlyList<ModuleDecl> modules, VerificationResult row)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(row);
        var owner = row.TargetFunction[(row.TargetFunction.LastIndexOf('.') + 1)..];
        return Locate(modules, row) is { } at ? $"{owner} \"{at.Block.Name}\"" : owner;
    }

    private static string? RowText(
        IReadOnlyList<ModuleDecl> modules, VerificationResult row, CallSiteSecrets secrets,
        Dictionary<ModuleDecl, BoundModule>? hirCache)
    {
        if (Locate(modules, row) is not { } at) return null;
        var function = at.Function ? FunctionOf(modules, row.TargetFunction) : null;
        BoundModule hir;
        if (hirCache is not null)
        {
            if (!hirCache.TryGetValue(at.Module, out hir!))
                hirCache[at.Module] = hir = HirBinder.Bind(at.Module, modules);
        }
        else
        {
            hir = HirBinder.Bind(at.Module, modules);
        }
        var inputs = DocRowDisclosure.RedactedInputs(function, secrets.RedactingTagNames, at.Row, hir.Row(at.Row));
        var tagged = secrets.TaggedFields.CollectRedacted(at.Row, DocRowDisclosure.ProtectedArguments(at.Row, at.TransitionRows, hir.Analysis, secrets.RedactingTagNames));
        var redacted = DocRowDisclosure.AddShownRedactions(at.Row, tagged, inputs, DocRowDisclosure.RedactsResult(function, secrets.RedactingTagNames));
        var owner = at.Function ? VerifyRowOwner.Function : at.TransitionRows ? VerifyRowOwner.Transitions : VerifyRowOwner.TypeAlias;
        return Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(at.Row, owner, redacted), owner);
    }

    private static int IndexOf(IReadOnlyList<CallRecord> calls, CallRecord call)
    {
        for (var i = 0; i < calls.Count; i++)
            if (ReferenceEquals(calls[i], call)) return i;
        return -1;
    }

    private static string Gave(CallRecord call, IReadOnlyList<RejectionKind> channels, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        var result = call.Result ?? Trulic.Runtime.Internal.TrulicRender.Absent;
        return call.Exit switch
        {
            CallExit.Returned => result,
            CallExit.Rejected => "rejects " + QualifiedRejection(result, call.RejectionType, channels, modules, config),
            _ => "throws " + result,
        };
    }

    private static string QualifiedRejection(
        string rendered, string? runtimeType, IReadOnlyList<RejectionKind> channels, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        var paren = rendered.IndexOf('(', StringComparison.Ordinal);
        var brace = rendered.IndexOf(" {", StringComparison.Ordinal);
        var split = paren < 0 ? brace : brace < 0 ? paren : Math.Min(paren, brace);
        var kind = split < 0 ? rendered : rendered[..split];
        var payload = split < 0 ? "" : rendered[split..];
        if (payload.Replace(" ", "", StringComparison.Ordinal) == "{}") payload = "";
        var selected = channels.FirstOrDefault(k => OutcomeObligationRule.RuntimeRejectionType(k, modules, config) == runtimeType);
        if (selected is null && runtimeType is null)
        {
            var candidates = channels.Where(k => k.Variant.Name == kind).ToList();
            if (candidates.Count == 1) selected = candidates[0];
        }
        if (runtimeType is not null && selected?.Variant.Fields.Count == 0) payload = "";
        return (selected?.Spelling ?? kind) + payload;
    }

    private static FunctionDecl? FunctionOf(IReadOnlyList<ModuleDecl> modules, string fqn)
    {
        var dot = fqn.LastIndexOf('.');
        if (dot < 0) return null;
        var module = modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declarations.OfType<FunctionDecl>().FirstOrDefault(f => f.Name == fqn[(dot + 1)..]);
    }

    private static (VerifyBlock Block, VerifyAssertion Row, bool Function, bool TransitionRows, ModuleDecl Module)? Locate(
        IReadOnlyList<ModuleDecl> modules, VerificationResult row)
    {
        var target = CheckOwners.DeclarationTarget(row.TargetFunction);
        var dot = target.LastIndexOf('.');
        if (dot < 0) return null;
        var moduleName = target[..dot];
        var owner = target[(dot + 1)..];
        foreach (var module in modules.Where(m => m.Name == moduleName))
        {
            foreach (var declaration in module.Declarations)
            {
                var (name, blocks, function, transitionRows) = declaration switch
                {
                    FunctionDecl f when !row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (f.Name, f.VerifyBlocks, true, false),
                    TypeAliasDecl a when row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (a.Name, a.VerifyBlocks, false, false),
                    ShapeDecl { Transitions: { } t } s => (s.Name, t.VerifyBlocks, false, true),
                    EntityDecl { Transitions: { } t } e => (e.Name, t.VerifyBlocks, false, true),
                    UnionDecl { Transitions: { } t } u => (u.Name, t.VerifyBlocks, false, true),
                    _ => (null, (IReadOnlyList<VerifyBlock>)[], false, false),
                };
                if (name != owner) continue;
                foreach (var block in blocks)
                    foreach (var assertion in block.Assertions)
                        if (assertion.Location.Line == row.Line && assertion.Location.Column == row.Column)
                            return (block, assertion, function, transitionRows, module);
            }
        }
        return null;
    }

    public static string Identity(IReadOnlyList<ModuleDecl> modules, VerificationResult row) =>
        $"{row.TargetFunction}: {Label(modules, row)} row at {row.Line}:{row.Column}";

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
