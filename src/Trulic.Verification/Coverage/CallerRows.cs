using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Runtime.Verification;

namespace Trulic.Verification.Coverage;

/// <summary>
/// How the rows of other functions read where they credit a function (#1278
/// D): a row counts wherever it runs, and its credit there is a labelled
/// sub-count of by example, never a kind of its own. A row is named by its
/// function and its verify block, <c>Price "Price"</c>.
/// </summary>
public static class CallerRows
{
    /// <summary>
    /// The evidence mix of <paramref name="fn"/> as one line, with the outcomes
    /// only callers' rows took named as a sub-count of by example:
    /// <c>2 outcomes · 2 by example (1 through callers: Checkout "Checkout")</c>.
    /// </summary>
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

    /// <summary>
    /// Each call of <paramref name="fn"/> that a caller's row made and that
    /// took an outcome no row of <paramref name="fn"/>'s own took, as the
    /// call and what it gave, and the row:
    /// <c>Clamp(3) → 3 (via Price "Price": (3) == 30)</c>. A rejection reads
    /// by its qualified kind, <c>rejects GateError.TooBig</c>, as a verify
    /// row states it. A private function with no outcomes or own rows also
    /// quotes verified subject calls that returned or rejected. Rows follow
    /// their execution order, and calls follow their entry order.
    /// <para>A quote redacts as a doc page redacts its own rows (ADR-0017,
    /// review r4438976623): an argument that holds a value carrying
    /// <c>@Secret</c> or another <c>blocks</c> tag, read at the call's site
    /// (<see cref="CallSiteSecrets"/>, review B5), the value a call gave when
    /// the return type carries one, and an input of
    /// the caller's row bound to such a parameter of the caller, each read
    /// <see cref="DocRedaction.Placeholder"/>.</para>
    /// </summary>
    public static IReadOnlyList<string> Quotes(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null) => QuotesCore(fn, modules, config, null);

    private static List<string> QuotesCore(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config, RejectionScope? scope)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(modules);
        // The outcomes each caller's row is credited with: no row of fn's
        // own took them.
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
        var redacting = DocRedaction.CollectRedactingTagNames(modules);
        var secrets = new CallSiteSecrets(modules, redacting);
        var secretResult = decl is not null && DocRedaction.ShouldRedact(decl.ReturnTags, redacting);
        var quotes = new List<string>();
        foreach (var (row, calls) in fn.Runs)
        {
            var ordinary = credited.TryGetValue(row, out var keys);
            if (!ordinary && (!straightPrivate || row.State != VerificationState.Verified || row.TargetFunction == fn.Target)) continue;
            var subjects = ordinary ? null : TrulicCoverage.SubjectCalls(row);
            var via = $"via {Label(modules, row)}" + (RowText(modules, row, secrets) is { } text ? $": {text}" : "");
            var recorded = row.Calls ?? [];
            var held = secrets.Of(row);
            foreach (var (call, took) in calls)
            {
                // A call no exit names ran no line and took nothing, and
                // nothing is known of how it left: there is no call to quote.
                // Nor is one that took only what fn's own rows take.
                if (call.Exit is null) continue;
                var at = IndexOf(recorded, call);
                if (ordinary ? !took.Overlaps(keys!)
                    : at < 0 || !subjects![at] || call.Function != fn.Target || call.Exit == CallExit.Threw) continue;
                var secretArguments = at < 0 ? null : held[at];
                // A record whose rendering shows a tagged field reads as the
                // placeholder whole (review N20, DocTaggedFields.Renders).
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

    /// <summary>What each function's doc page shows of the callers' rows
    /// that took its outcomes or supply a straight-line private example,
    /// keyed <c>Module.Function</c>. See <see cref="Quotes"/>.</summary>
    public static IReadOnlyDictionary<string, DocCallerCredit> DocCredit(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var credit = new Dictionary<string, DocCallerCredit>(StringComparer.Ordinal);
        var coverage = TrulicCoverage.Compute(run);
        var measured = OutcomeObligationRule.PrivateRejectionObligations(run.Modules, coverage, run.Config);
        var scopes = run.Modules.GroupBy(m => m.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => RejectionScope.For(g.First(), run.Modules.ToList()), StringComparer.Ordinal);
        foreach (var fn in coverage)
        {
            var quotes = QuotesCore(fn, run.Modules, run.Config, scopes.GetValueOrDefault(fn.ModuleName));
            measured.TryGetValue(fn.Target, out var obligations);
            if (quotes.Count > 0 || obligations is not null)
                credit[fn.Target] = new DocCallerCredit(Summary(fn, run.Modules), quotes) { Obligations = obligations };
        }
        return credit;
    }

    /// <summary>The name a row reads by: its function (or the declaration
    /// that owns its <c>transitions</c> block) and its verify block,
    /// <c>Price "Price"</c>. A row whose block is not found reads by its
    /// owner alone.</summary>
    public static string Label(IReadOnlyList<ModuleDecl> modules, VerificationResult row)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(row);
        var owner = row.TargetFunction[(row.TargetFunction.LastIndexOf('.') + 1)..];
        return Locate(modules, row) is { } at ? $"{owner} \"{at.Block.Name}\"" : owner;
    }

    /// <summary>The caller's row as written, with each input bound to a
    /// redacting parameter of the caller, and each value written at a tagged
    /// field (review N20), read as the placeholder, as the caller's own page
    /// shows it.</summary>
    private static string? RowText(
        IReadOnlyList<ModuleDecl> modules, VerificationResult row, CallSiteSecrets secrets)
    {
        if (Locate(modules, row) is not { } at) return null;
        var function = FunctionOf(modules, row.TargetFunction);
        var owner = function is null
            ? null
            : modules.FirstOrDefault(module => module.Declarations.Contains(function));
        var typed = owner is null ? null : ModuleAnalysis.Build(owner, modules).Typed;
        var secret = at.Function ? secrets.Declared(function, at.Row, typed) : [];
        var assertion = secret.Count == 0
            ? at.Row
            : at.Row with
            {
                Inputs = [.. at.Row.Inputs.Select((input, i) =>
                    secret.Contains(i)
                        ? input is FieldAssignment named
                            ? named with { Value = new IdentifierExpr(DocRedaction.Placeholder, named.Value.Location) }
                            : new IdentifierExpr(DocRedaction.Placeholder, input.Location)
                        : input)],
            };
        return Formatter.FormatVerifyRow(secrets.TaggedFields.Redact(assertion), at.Function);
    }

    /// <summary>The position of <paramref name="call"/> in the row's
    /// records, by reference.</summary>
    private static int IndexOf(IReadOnlyList<CallRecord> calls, CallRecord call)
    {
        for (var i = 0; i < calls.Count; i++)
            if (ReferenceEquals(calls[i], call)) return i;
        return -1;
    }

    /// <summary>What the call gave: the value it returned, the qualified
    /// kind it rejected with, or the exception that left it. A call with an
    /// exit always has a result.</summary>
    private static string Gave(CallRecord call, IReadOnlyList<RejectionKind> channels, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        var result = call.Result ?? Trulic.Runtime.TrulicRender.Absent;
        return call.Exit switch
        {
            CallExit.Returned => result,
            CallExit.Rejected => "rejects " + QualifiedRejection(result, call.RejectionType, channels, modules, config),
            _ => "throws " + result,
        };
    }

    /// <summary>The payload keeps its rendering; the channel's semantic
    /// owner and runtime identity supply the qualified rejection name. A kind
    /// renders as §3.1.2 states: its name, then <c>(…)</c> for one field or
    /// <c> { … }</c> for two or more.</summary>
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

    /// <summary>The verify block and row a result reports, by the row's
    /// position, and whether it is a function's row (rather than a
    /// transition's).</summary>
    private static (VerifyBlock Block, VerifyAssertion Row, bool Function)? Locate(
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
                var (name, blocks, function) = declaration switch
                {
                    FunctionDecl f when !row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (f.Name, f.VerifyBlocks, true),
                    TypeAliasDecl a when row.TargetFunction.StartsWith("check:", StringComparison.Ordinal) => (a.Name, a.VerifyBlocks, false),
                    ShapeDecl { Transitions: { } t } s => (s.Name, t.VerifyBlocks, false),
                    EntityDecl { Transitions: { } t } e => (e.Name, t.VerifyBlocks, false),
                    UnionDecl { Transitions: { } t } u => (u.Name, t.VerifyBlocks, false),
                    _ => (null, (IReadOnlyList<VerifyBlock>)[], false),
                };
                if (name != owner) continue;
                foreach (var block in blocks)
                    foreach (var assertion in block.Assertions)
                        if (assertion.Location.Line == row.Line && assertion.Location.Column == row.Column)
                            return (block, assertion, function);
            }
        }
        return null;
    }

    /// <summary>A payload-free former row identity, including its original position.</summary>
    public static string Identity(IReadOnlyList<ModuleDecl> modules, VerificationResult row) =>
        $"{row.TargetFunction}: {Label(modules, row)} row at {row.Line}:{row.Column}";

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
