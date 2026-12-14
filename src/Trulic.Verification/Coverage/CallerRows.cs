using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Coverage;

public static class CallerRows
{
    public static string Summary(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(modules);
        return SummaryCore(fn, row => Label(modules, row));
    }

    private static string SummaryCore(FunctionCoverage fn, Func<VerificationResult, string> label)
    {
        var mix = fn.Mix;
        var parts = new List<string> { Count(mix.Outcomes, "outcome", "outcomes") };
        if (mix.ByExample > 0)
        {
            var example = $"{mix.ByExample} by example";
            if (mix.ThroughCallers > 0)
            {
                var labels = fn.Outcomes
                    .SelectMany(o => o.ThroughCallers)
                    .Select(label)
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
        Trulic.Compiler.Config.TrulicProjectConfig? config = null) => QuotesCore(fn, modules, null, config, null, null, null);

    private static List<string> QuotesCore(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<BoundModule>? sharedBound, Trulic.Compiler.Config.TrulicProjectConfig? config,
        RejectionScope? scope, HashSet<string>? sharedRedacting, CallSiteSecrets? sharedSecrets)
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
        var bound = sharedBound ?? HirBinder.Bind(modules);
        var decl = FunctionOf(bound, fn.Target);
        var straightPrivate = decl is { Visibility: Visibility.Private }
            && !fn.Outcomes.Any() && !decl.Verify.Any(b => b.Rows.Length > 0);
        if (credited.Count == 0 && !straightPrivate) return [];
        var owner = bound.FirstOrDefault(m => m.Name == fn.ModuleName);
        var channels = decl is not null && owner is not null
            ? decl.ChannelsIn((scope ?? RejectionScope.For(owner.Syntax, modules.ToList())).Domains).Kinds
            : Array.Empty<RejectionKind>();
        var name = fn.Target[(fn.Target.LastIndexOf('.') + 1)..];
        var redacting = sharedRedacting ?? DocRedaction.CollectRedactingTagNames(bound);
        var secrets = sharedSecrets ?? new CallSiteSecrets(bound, redacting);
        var secretResult = decl is not null && DocRedaction.ShouldRedact(decl.ReturnTags, redacting);
        var quotes = new List<string>();
        foreach (var (row, calls) in fn.Runs)
        {
            var ordinary = credited.TryGetValue(row, out var keys);
            if (!ordinary && (!straightPrivate || row.State != VerificationState.Verified || row.TargetFunction == fn.Target)) continue;
            var subjects = ordinary ? null : TrulicCoverage.SubjectCalls(row);
            var via = $"via {Label(bound, row)}" + (RowText(bound, row, secrets) is { } text ? $": {text}" : "");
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
        var bound = BindModules(run.Modules, run.Analysis);
        var redacting = DocRedaction.CollectRedactingTagNames(bound);
        var secrets = new CallSiteSecrets(bound, redacting);
        foreach (var fn in coverage)
        {
            var quotes = QuotesCore(fn, run.Modules, bound, run.Config, scopes.GetValueOrDefault(fn.ModuleName), redacting, secrets);
            measured.TryGetValue(fn.Target, out var obligations);
            if (quotes.Count > 0 || obligations is not null)
                credit[fn.Target] = new DocCallerCredit(SummaryCore(fn, row => Label(bound, row)), quotes) { Obligations = obligations };
        }
        return credit;
    }

    public static string Label(IReadOnlyList<ModuleDecl> modules, VerificationResult row)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(row);
        var owner = row.TargetFunction[(row.TargetFunction.LastIndexOf('.') + 1)..];
        return BlockName(modules, row) is { } name ? $"{owner} \"{name}\"" : owner;
    }

    private static string Label(IReadOnlyList<BoundModule> modules, VerificationResult row)
    {
        var owner = row.TargetFunction[(row.TargetFunction.LastIndexOf('.') + 1)..];
        return Locate(modules, row) is { } at ? $"{owner} \"{at.Block.Name}\"" : owner;
    }

    private static IReadOnlyList<BoundModule> BindModules(IReadOnlyList<ModuleDecl> modules, AnalysisResult? semantic) =>
        semantic is not null
        && (semantic.Inputs ?? semantic.Modules) is { } semanticInputs
        && semanticInputs.Count == modules.Count
        && semanticInputs.Select((m, idx) => ReferenceEquals(m, modules[idx])).All(same => same)
            ? semantic.Hir
            : HirBinder.Bind(modules);

    private static string? RowText(IReadOnlyList<BoundModule> modules, VerificationResult row, CallSiteSecrets secrets)
    {
        if (Locate(modules, row) is not { } at) return null;
        var function = at.Function ? FunctionOf(modules, row.TargetFunction) : null;
        var inputs = DocRowDisclosure.RedactedInputs(function, secrets.RedactingTagNames, at.Row);
        var tagged = secrets.TaggedFields.CollectRedacted(at.Row, DocRowDisclosure.ProtectedArguments(at.Row, at.TransitionRows, at.Module, secrets.RedactingTagNames));
        var redacted = DocRowDisclosure.AddShownRedactions(at.Row, tagged, inputs, DocRowDisclosure.RedactsResult(function, secrets.RedactingTagNames));
        var owner = at.Function ? VerifyRowOwner.Function : at.TransitionRows ? VerifyRowOwner.Transitions : VerifyRowOwner.TypeAlias;
        return TryFormatVerifyRow(at.Module, at.Row, owner, redacted)
            ?? FormatVerifyRowFallback(at.Module, at.Row, owner, redacted);
    }

    private static string? TryFormatVerifyRow(
        BoundModule module, BoundVerifyRow row, VerifyRowOwner owner, HashSet<AstNode>? redacted)
    {
        if (module.Syntax.SyntaxTree?.AstMap is not { } map || row.Synthesized)
            return null;
        if (map.NodeOf(row.Syntax) is not { } syntax || map.IsDesugared(row.Syntax))
            return null;
        HashSet<SyntaxNode>? redactedSyntax = null;
        if (redacted is { Count: > 0 })
        {
            redactedSyntax = new HashSet<SyntaxNode>();
            foreach (var item in redacted)
            {
                if (map.NodeOf(item) is not { } itemSyntax || map.IsDesugared(item))
                    return null;
                redactedSyntax.Add(itemSyntax);
            }
        }
        return Formatter.FormatVerifyRowNode(syntax, owner, redactedSyntax);
    }

    private static string FormatVerifyRowFallback(
        BoundModule module, BoundVerifyRow row, VerifyRowOwner owner, HashSet<AstNode>? redacted)
    {
        var map = module.Syntax.SyntaxTree?.AstMap;
        string FormatInput(BoundRowInput input) => HirBinder.Unwrap(input.Value) switch
        {
            BoundFieldInit { IsMapEntry: false } named =>
                $"{string.Join(".", named.Path)}: {FormatFallbackExpr(named.Value, map, redacted)}",
            _ => FormatFallbackExpr(input.Value, map, redacted),
        };

        string inputs;
        if (owner != VerifyRowOwner.Transitions)
        {
            inputs = (row.SubjectExplicit ? "it(" : "(") + string.Join(", ", row.Inputs.Select(FormatInput)) + ")";
        }
        else
        {
            inputs = row.Inputs.Length > 0 ? FormatFallbackExpr(row.Inputs[0].Value, map, redacted) : "()";
            if (row.HasFromState && row.Inputs.Length > 1)
                inputs += " from " + FormatFallbackExpr(row.Inputs[1].Value, map, redacted);
        }

        var expected = row.Expectation;
        string expectation;
        if (expected.PatternItems is { } items)
        {
            var renderedItems = items.Select(item =>
                item.Field is { } field
                    ? $"{string.Join(".", field.Path)}: {FormatFallbackExpr(field.Value, map, redacted)}"
                    : item.Predicate is { } predicate
                        ? IsRedacted(predicate, redacted)
                            ? DocRedaction.Placeholder
                            : FormatFallbackExpr(predicate, map, redacted)
                        : DocRedaction.Placeholder);
            expectation = "is { " + string.Join(", ", renderedItems) + " }";
        }
        else if (expected.TaggedWith is { } tags)
        {
            expectation = "is " + FormatFallbackExpr(expected.Equality!, map, redacted)
                + (expected.NotTagged ? " not" : "") + " tagged ["
                + string.Join(", ", tags.Select(t => "@" + t.Name)) + "]";
        }
        else if (expected.Rejects is { } rejects)
        {
            expectation = "rejects " + FormatFallbackExpr(rejects, map, redacted);
        }
        else if (expected.Emits is { } emits)
        {
            expectation = "== " + FormatFallbackExpr(expected.Equality!, map, redacted)
                + " emits [" + string.Join(", ", emits.Select(v => FormatFallbackExpr(v, map, redacted))) + "]";
        }
        else
        {
            var keyword = expected.SpelledIs
                ? expected.Comparison == "!=" ? "is not" : "is"
                : expected.Comparison;
            expectation = $"{keyword} {FormatFallbackExpr(expected.Equality!, map, redacted)}";
        }

        return Formatter.FormatVerifyRow(inputs + " " + expectation, owner);
    }

    private static bool IsRedacted(BoundExpr expr, HashSet<AstNode>? redacted) =>
        redacted is not null && (redacted.Contains(expr.Syntax) || redacted.Contains(HirBinder.Unwrap(expr).Syntax));

    private static string FormatFallbackExpr(BoundExpr expr, AstSyntaxMap? map, HashSet<AstNode>? redacted)
    {
        if (IsRedacted(expr, redacted))
            return DocRedaction.Placeholder;
        var unwrapped = HirBinder.Unwrap(expr);
        if (map is not null && !unwrapped.Synthesized
            && map.NodeOf(unwrapped.Syntax) is { } syntax && !map.IsDesugared(unwrapped.Syntax))
        {
            if (redacted is not { Count: > 0 })
                return Formatter.FormatExpressionNode(syntax);
            var redactedSyntax = new HashSet<SyntaxNode>();
            var allMapped = true;
            foreach (var item in redacted)
            {
                if (map.NodeOf(item) is { } itemSyntax && !map.IsDesugared(item))
                    redactedSyntax.Add(itemSyntax);
                else
                    allMapped = false;
            }
            if (allMapped)
                return Formatter.FormatExpressionNode(syntax, redacted: redactedSyntax);
        }
        return unwrapped.Synthesized
            ? AstShape.Format(unwrapped)
            : redacted is { Count: > 0 }
                ? DocBoundSpelling.Format(unwrapped, redacted, map)
                : unwrapped.Spelling;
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

    private static BoundFunctionDecl? FunctionOf(IReadOnlyList<BoundModule> modules, string fqn)
    {
        var dot = fqn.LastIndexOf('.');
        if (dot < 0) return null;
        var module = modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declaration<BoundFunctionDecl>(fqn[(dot + 1)..]);
    }

    private static (BoundVerify Block, BoundVerifyRow Row, bool Function, bool TransitionRows, BoundModule Module)? Locate(
        IReadOnlyList<BoundModule> modules, VerificationResult row)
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
                    BoundFunctionDecl f when !row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (f.Name, f.Verify, true, false),
                    BoundTypeAliasDecl a when row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (a.Name, a.Verify, false, false),
                    BoundRecordDecl { Transitions: { } t } r => (r.Name, t.Verify, false, true),
                    BoundUnionDecl { Transitions: { } t } u => (u.Name, t.Verify, false, true),
                    _ => ((string?)null, ImmutableArray<BoundVerify>.Empty, false, false),
                };
                if (name != owner) continue;
                foreach (var block in blocks)
                    foreach (var assertion in block.Rows)
                        if (assertion.Location.Line == row.Line && assertion.Location.Column == row.Column)
                            return (block, assertion, function, transitionRows, module);
            }
        }
        return null;
    }

    private static string? BlockName(IReadOnlyList<ModuleDecl> modules, VerificationResult row)
    {
        var target = CheckOwners.DeclarationTarget(row.TargetFunction);
        var dot = target.LastIndexOf('.');
        if (dot < 0) return null;
        var moduleName = target[..dot];
        var owner = target[(dot + 1)..];
        foreach (var module in modules.Where(m => m.Name == moduleName))
        {
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
            {
                foreach (var declaration in syntax.Declarations)
                {
                    var (name, blocks) = declaration switch
                    {
                        FunctionDeclarationSyntax f when !row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (f.Name, f.VerifyBlocks),
                        TypeAliasDeclarationSyntax a when row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (a.Name, a.VerifyBlocks),
                        RecordDeclarationSyntax { Transitions: { } t } r => (r.Name, t.VerifyBlocks),
                        UnionDeclarationSyntax { Transitions: { } t } u => (u.Name, t.VerifyBlocks),
                        _ => (null, (IReadOnlyList<VerifyBlockSyntax>)[]),
                    };
                    if (name != owner) continue;
                    foreach (var block in blocks)
                        foreach (var assertion in block.Assertions)
                            if (assertion.Location.Line == row.Line && assertion.Location.Column == row.Column)
                                return block.Name;
                }
            }
            else if (Locate([HirBinder.Bind(module, modules)], row) is { } at)
            {
                return at.Block.Name;
            }
        }
        return null;
    }

    public static string Identity(IReadOnlyList<ModuleDecl> modules, VerificationResult row) =>
        $"{row.TargetFunction}: {Label(modules, row)} row at {row.Line}:{row.Column}";

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
