using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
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
    /// row states it. Rows in the order they ran the body, calls in the order
    /// they began.
    /// <para>A quote redacts as a doc page redacts its own rows (ADR-0017,
    /// review r4438976623): an argument that holds a value carrying
    /// <c>@Secret</c> or another <c>blocks</c> tag, read at the call's site
    /// (<see cref="CallSiteSecrets"/>, review B5), the value a call gave when
    /// the return type carries one, and an input of
    /// the caller's row bound to such a parameter of the caller, each read
    /// <see cref="DocRedaction.Placeholder"/>.</para>
    /// </summary>
    public static IReadOnlyList<string> Quotes(FunctionCoverage fn, IReadOnlyList<ModuleDecl> modules)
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
        if (credited.Count == 0) return [];
        var decl = FunctionOf(modules, fn.Target);
        var owner = modules.FirstOrDefault(m => m.Name == fn.ModuleName);
        var name = fn.Target[(fn.Target.LastIndexOf('.') + 1)..];
        var redacting = DocRedaction.CollectRedactingTagNames(modules);
        var secrets = new CallSiteSecrets(modules, redacting);
        var secretResult = decl is not null && DocRedaction.ShouldRedact(decl.ReturnTags, redacting);
        var quotes = new List<string>();
        foreach (var (row, calls) in fn.Runs)
        {
            if (!credited.TryGetValue(row, out var keys)) continue;
            var via = $"via {Label(modules, row)}" + (RowText(modules, row, secrets) is { } text ? $": {text}" : "");
            var recorded = row.Calls ?? [];
            var held = secrets.Of(row);
            foreach (var (call, took) in calls)
            {
                // A call no exit names ran no line and took nothing, and
                // nothing is known of how it left: there is no call to quote.
                // Nor is one that took only what fn's own rows take.
                if (call.Exit is null || !took.Overlaps(keys)) continue;
                var at = IndexOf(recorded, call);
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
                    : Gave(call, decl, owner, modules);
                var quote = $"{name}({string.Join(", ", arguments)}) → {gave} ({via})";
                if (!quotes.Contains(quote, StringComparer.Ordinal)) quotes.Add(quote);
            }
        }
        return quotes;
    }

    /// <summary>What each function's doc page shows of the callers' rows
    /// that took its outcomes, keyed <c>Module.Function</c>: only functions
    /// such a row credited.</summary>
    public static IReadOnlyDictionary<string, DocCallerCredit> DocCredit(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var credit = new Dictionary<string, DocCallerCredit>(StringComparer.Ordinal);
        foreach (var fn in TrulicCoverage.Compute(run))
        {
            var quotes = Quotes(fn, run.Modules);
            var module = run.Modules.Single(m => m.Name == fn.ModuleName);
            var function = module.Declarations.OfType<FunctionDecl>().Single(f => $"{module.Name}.{f.Name}" == fn.Target);
            var obligations = OutcomeObligationRule.PrivateRejectionObligations(module, function, run.Modules, fn, run.Config);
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
    private static string? RowText(IReadOnlyList<ModuleDecl> modules, VerificationResult row, CallSiteSecrets secrets)
    {
        if (Locate(modules, row) is not { } at) return null;
        var secret = at.Function ? secrets.Declared(FunctionOf(modules, row.TargetFunction)) : [];
        var assertion = secret.Count == 0
            ? at.Row
            : at.Row with
            {
                Inputs = [.. at.Row.Inputs.Select((input, i) =>
                    secret.Contains(i) ? new IdentifierExpr(DocRedaction.Placeholder, input.Location) : input)],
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
    private static string Gave(CallRecord call, FunctionDecl? decl, ModuleDecl? owner, IReadOnlyList<ModuleDecl> modules)
    {
        var result = call.Result ?? Trulic.Runtime.TrulicRender.Absent;
        return call.Exit switch
        {
            CallExit.Returned => result,
            CallExit.Rejected => "rejects " + QualifiedRejection(result, decl, owner, modules),
            _ => "throws " + result,
        };
    }

    /// <summary><c>TooBig { }</c> as <c>GateError.TooBig</c>: the kind
    /// qualified by the error type of the function's <c>rejects</c> clause
    /// that declares it, its payload kept when it has one. The error type is
    /// the one the clause's name binds to from the function's module (review
    /// N13): declared there, or imported into it, never a type of the same
    /// name another module declares.</summary>
    private static string QualifiedRejection(
        string rendered, FunctionDecl? decl, ModuleDecl? owner, IReadOnlyList<ModuleDecl> modules)
    {
        var brace = rendered.IndexOf(" {", StringComparison.Ordinal);
        var kind = brace < 0 ? rendered : rendered[..brace];
        var payload = brace < 0 ? "" : rendered[brace..];
        if (payload.Replace(" ", "", StringComparison.Ordinal) == "{}") payload = "";
        var error = (decl?.RejectsChannels ?? [])
            .Select(c => ErrorNamed(c.Name, owner, modules))
            .FirstOrDefault(e => e is not null && e.Variants.Any(v => v.Name == kind));
        return (error is null ? kind : $"{error.Name}.{kind}") + payload;
    }

    /// <summary>The error type <paramref name="name"/> binds to in
    /// <paramref name="owner"/>: its own declaration, or the one a module it
    /// imports declares, by the import's name list or the whole
    /// module.</summary>
    private static ErrorDecl? ErrorNamed(string name, ModuleDecl? owner, IReadOnlyList<ModuleDecl> modules)
    {
        if (owner is null) return null;
        var imported = owner.Imports
            .Where(i => i.TypeList.Count == 0 || i.TypeList.Contains(name, StringComparer.Ordinal))
            .Select(i => modules.FirstOrDefault(m => m.Name == i.ModulePath));
        return new[] { owner }.Concat(imported)
            .SelectMany(m => m?.Declarations.OfType<ErrorDecl>() ?? [])
            .FirstOrDefault(e => e.Name == name);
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
        var dot = row.TargetFunction.LastIndexOf('.');
        if (dot < 0) return null;
        var moduleName = row.TargetFunction[..dot];
        var owner = row.TargetFunction[(dot + 1)..];
        foreach (var module in modules.Where(m => m.Name == moduleName))
        {
            foreach (var declaration in module.Declarations)
            {
                var (name, blocks, function) = declaration switch
                {
                    FunctionDecl f => (f.Name, f.VerifyBlocks, true),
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

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
