using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>The values whose payload fields a page can hide: the events a function emits, or the rejections it
/// raises.</summary>
internal enum PayloadKind
{
    Event,
    Rejection,
}

public static partial class TaintAnalyzer
{
    /// <summary>The payload fields of the events or rejections a row expects that a page hides. A key names a case
    /// (<see cref="PayloadCaseKey"/>) and a field (<c>.Code</c>), every field of a case (<c>.*</c>), every case of a
    /// union (<c>|*</c> after <see cref="PayloadUnionKey"/>), or every field of every value (<see cref="AnyPayload"/>).
    /// <paramref name="matched"/> holds the keys the function produces. A failed row can expect a value the function
    /// did not produce, so a field outside them is hidden too.</summary>
    internal sealed class HiddenPayloadFields(HashSet<string> keys, HashSet<string> matched)
    {
        /// <summary>Whether the page hides <paramref name="field"/> of a value of the case <paramref name="caseKey"/>.
        /// A field the page cannot name is hidden.</summary>
        public bool Hides(string caseKey, string? field)
        {
            var union = caseKey.Substring(0, caseKey.LastIndexOf('|')) + "|*";
            return field is null
                || keys.Contains(AnyPayload)
                || keys.Contains(union)
                || keys.Contains(caseKey + ".*")
                || keys.Contains(caseKey + "." + field)
                || !(matched.Contains(union) || matched.Contains(caseKey + ".*") || matched.Contains(caseKey + "." + field));
        }
    }

    /// <summary>The union or error that <paramref name="type"/> names or is a case of, with its module; null when the
    /// type is unresolved. Two unions can have a case of the same name.</summary>
    internal static string? PayloadUnionKey(BoundType? type) => type?.Identity switch
    {
        BoundTypeIdentity.Case union => union.ModuleName + "|" + union.UnionName,
        BoundTypeIdentity.Declared declared => declared.ModuleName + "|" + declared.Name,
        BoundTypeIdentity.BuiltIn builtIn => "|" + builtIn.Name,
        _ => null,
    };

    /// <summary>The case <paramref name="caseName"/> of the union that <paramref name="type"/> names or is a case of;
    /// null when the type is unresolved.</summary>
    internal static string? PayloadCaseKey(BoundType? type, string caseName) =>
        PayloadUnionKey(type) is { } union
            ? union + "|" + (type!.Identity is BoundTypeIdentity.Case written ? written.CaseName : caseName)
            : null;

    /// <summary>The case a record such as <c>Block.Refused { … }</c> builds. The typing gives a case of a check's
    /// rejection to the built-in <c>ValidationError</c>; its written qualifier names the error.</summary>
    internal static string? PayloadCaseKey(BoundRecord record, string caseName, ModuleAnalysis analysis) =>
        PayloadCaseKey(
            record.Type is { Identity: BoundTypeIdentity.BuiltIn { Name: "ValidationError" } } validation
                && HirBinder.WrittenErrorOwner(new BoundVariantSymbol(validation, caseName), record.Syntax, analysis) is { } owner
                ? owner
                : record.Type,
            caseName);

    /// <summary>The rejection group <paramref name="group"/>; null when its module is unknown.</summary>
    internal static string? PayloadUnionKey(VariantDomain group) => group.DeclaringModule switch
    {
        null => null,
        VariantDomains.BuiltInModule => "|" + group.Name,
        var module => module + "|" + group.Name,
    };

    /// <summary>The case <paramref name="caseName"/> of the rejection group <paramref name="group"/>; null when the
    /// group's module is unknown.</summary>
    internal static string? PayloadCaseKey(VariantDomain group, string caseName) =>
        PayloadUnionKey(group) is { } union ? union + "|" + caseName : null;

    private const string AnyPayload = "*";

    private static Dictionary<string, HashSet<string>> RejectionFields(
        BoundPattern pattern, VariantDomain? domain, Dictionary<string, HashSet<string>> flow, TaintContext ctx)
    {
        var fields = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (MatchArmSubsumption.VariantName(pattern) is not { } variant
            || domain?.PayloadOf(variant) is not { } payload)
            return fields;

        var owner = domain.DeclaringModule is { } module ? ctx.ContextForModule(module) : ctx;
        var union = PayloadUnionKey(domain);
        var key = PayloadCaseKey(domain, variant);
        foreach (var field in payload)
        {
            var tags = fields[field.Name] = new(field.TagNames.Where(owner.IsPropagating));
            foreach (var pair in flow)
                if (key is null || pair.Key == AnyPayload || pair.Key == union + "|*"
                    || pair.Key == key + ".*" || pair.Key == key + "." + field.Name)
                    tags.UnionWith(pair.Value);
        }
        return fields;
    }

    /// <summary>The tags each payload field of the values of <paramref name="kind"/> that <paramref name="function"/>
    /// produces can carry, by key of <see cref="HiddenPayloadFields"/>. A value the walk does not reach in its scope can
    /// carry any value the function reads into any field. So can an event of a function it calls, and a rejection a
    /// call forwards, for each error the callee raises.</summary>
    private static Dictionary<string, HashSet<string>> PayloadFlow(
        BoundFunctionDecl function, TaintContext ctx, PayloadKind kind, HashSet<BoundFunctionDecl>? visiting = null)
    {
        var flow = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        visiting ??= new HashSet<BoundFunctionDecl>(SameSyntax.Instance) { function };
        var parameters = ParameterScope(function, ctx);
        var reached = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var roots = new List<BoundNode>();
        if (kind == PayloadKind.Rejection)
        {
            foreach (var parameter in function.Parameters)
                if (parameters.TryGetTags(parameter.Name, out var tags))
                    foreach (var error in ParameterLandingErrors(parameter.Type.Type, ctx.Analysis))
                        Add(flow, error, tags);
            foreach (var check in function.Checks)
            {
                AddPayload(check.Rejects, function, ctx, new LocalScope(parameters), flow);
                roots.Add(check.Rejects);
            }
        }
        if (function.Body is { } body)
        {
            CollectPayload(body, kind, function, ctx, new LocalScope(parameters), flow, reached);
            roots.Add(body);
        }
        var unscoped = kind == PayloadKind.Event
            ? UnscopedEvents(function, ctx, reached)
            : ForwardedRejections(function, ctx, roots, reached, parameters, flow, visiting);
        if (unscoped.Count > 0)
        {
            var every = EveryFlow(function, kind, ctx, parameters, visiting);
            foreach (var key in unscoped)
                Add(flow, key, every);
        }
        return flow;
    }

    private static List<string> UnscopedEvents(BoundFunctionDecl function, TaintContext ctx, HashSet<SyntaxNode> reached) =>
        function.Body is { } body && HirWalk.DescendantsAndSelf(body).Any(node => node switch
        {
            BoundEmit emit => !reached.Contains(emit.Syntax),
            BoundCall { Target: BoundDeclarationSymbol callee } => ctx.Analysis.FunctionEmits(callee.Module, callee.Name)
                || (ctx.Analysis.FunctionIn(callee.Module, callee.Name) is { } declared
                    && ctx.Analysis.FunctionEmits(declared.Module.Name, declared.Name)),
            _ => false,
        })
            ? [AnyPayload]
            : [];

    /// <summary>Adds to <paramref name="flow"/> the rejections a call in <paramref name="function"/> forwards from a
    /// declared function whose arguments read only parameters: the callee's own flow, each parameter replaced by the
    /// argument. A value that lands at a type with checks can raise each error those checks name, carrying the
    /// value. Returns the keys the walk cannot read field by field: every rejection when a <c>reject</c> sits outside
    /// the walk, each error another declared function forwards or a landing of a value that reads a local raises, and
    /// each built-in fault any other call can forward.</summary>
    private static List<string> ForwardedRejections(
        BoundFunctionDecl function, TaintContext ctx, List<BoundNode> roots, HashSet<SyntaxNode> reached,
        LocalScope parameters, Dictionary<string, HashSet<string>> flow, HashSet<BoundFunctionDecl> visiting)
    {
        var keys = new List<string>();
        var nodes = roots.SelectMany(HirWalk.DescendantsAndSelf).ToList();
        if (nodes.Any(node => node is BoundReject reject && !reached.Contains(reject.Syntax)))
            return [AnyPayload];
        var handled = new HashSet<BoundNode>(SameSyntax.Instance);
        foreach (var node in nodes)
            if (node is BoundMatch { Handled: not null } match && HirBinder.Unwrap(match.Subject) is BoundCall subject)
                handled.Add(subject);
        foreach (var node in nodes)
        {
            if (node is not BoundCall call || handled.Contains(call) || call.Target is BoundVariantSymbol)
                continue;
            if (AppliedCallee(call, ctx) is { } applied)
            {
                if (applied.Callee.EffectiveRejectsType is null)
                    continue;
                if (!applied.Callee.IsExtern
                    && applied.Arguments.All(argument => ReadsOnly(argument, parameters))
                    && visiting.Add(applied.Callee))
                {
                    foreach (var pair in PayloadFlow(applied.Callee, applied.Context, PayloadKind.Rejection, visiting))
                        Add(flow, pair.Key, ExpandSummaryAtCallSite(pair.Value, applied.Arguments, function, ctx, parameters));
                    visiting.Remove(applied.Callee);
                    continue;
                }
                var raised = applied.Callee.IsExtern ? [applied.Callee.EffectiveRejectsType] : applied.Callee.Rejects.ToList();
                foreach (var error in raised)
                    keys.Add(PayloadUnionKey(error.Type ?? error.Bind(applied.Context.Analysis)) is { } union ? union + "|*" : AnyPayload);
            }
            else if (call.Target is BoundDeclarationSymbol target)
            {
                // A call of a type builds a value; its checks reject where the value lands.
                if (ctx.Analysis.FunctionIn(target.Module, target.Name) is not null)
                    keys.Add(AnyPayload);
            }
            else
                foreach (var error in function.Rejects)
                    if ((error.Type ?? error.Bind(ctx.Analysis))?.Identity is BoundTypeIdentity.BuiltIn builtIn)
                        keys.Add("|" + builtIn.Name + "|*");
        }
        if (function.WrittenSyntax is { } written)
        {
            var values = new Dictionary<SyntaxNode, BoundExpr>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            foreach (var value in nodes.OfType<BoundExpr>())
                if (!values.ContainsKey(value.Syntax))
                    values[value.Syntax] = value;
            foreach (var landing in LandingSites.InFunction(written, ctx.Analysis))
            {
                var errors = RejectionChannels.LandingKinds(
                        landing.Type, landing.Module, RejectionChannels.ScopeOf(landing.Declaring, ctx.Analysis))
                    .Select(raised => PayloadUnionKey(raised.Group) is { } union ? union + "|*" : AnyPayload)
                    .ToList();
                if (values.TryGetValue(landing.Node, out var landed) && ReadsOnly(landed, parameters))
                    foreach (var error in errors)
                        Add(flow, error, InferExpressionTags(landed, function, ctx, parameters));
                else
                    keys.AddRange(errors);
            }
        }
        return keys;
    }

    /// <summary>The keys of each error that a type with checks on the alias path of <paramref name="type"/>, or of one
    /// of its type arguments, raises with the argument before the function runs.</summary>
    private static List<string> ParameterLandingErrors(BoundType? type, ModuleAnalysis analysis)
    {
        var errors = new List<string>();
        var pending = new Stack<BoundType>();
        var seen = new HashSet<BoundType>();
        if (type is not null)
            pending.Push(type);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;
            var path = analysis.ResolveBaseType(current) is { } resolved
                ? resolved.AliasPath.Append(resolved.Base)
                : [current];
            foreach (var step in path)
            {
                foreach (var argument in step.TypeArguments)
                    pending.Push(argument);
                if (analysis.DeclarationOf(step) is not { } declaration)
                    continue;
                var checkedType = declaration.Declaration is TypeAliasDeclarationSyntax { Checks.Count: > 0 } alias
                    ? CheckedType.Of(alias)
                    : CheckedType.OfRecord(declaration.Declaration);
                if (checkedType is null)
                    continue;
                errors.AddRange(RejectionChannels.LandingKinds(
                        checkedType, declaration.Module.Name, RejectionChannels.ScopeOf(declaration.Module, analysis))
                    .Select(raised => PayloadUnionKey(raised.Group) is { } union ? union + "|*" : AnyPayload));
            }
        }
        return errors;
    }

    /// <summary>Whether every name <paramref name="value"/> reads is a parameter bound in <paramref name="scope"/>.
    /// A local or an arm name can have the name of a parameter.</summary>
    private static bool ReadsOnly(BoundExpr value, LocalScope scope) =>
        HirWalk.DescendantsAndSelf(value).All(node => node switch
        {
            BoundParameterReference parameter => scope.IsBound(parameter.Name),
            BoundReference => false,
            BoundLambda or BoundIt => false,
            _ => true,
        });

    /// <summary>Every tag a value of <paramref name="function"/> can carry: each parameter, each value its body
    /// computes, and each protected value that a function it calls puts in a payload of <paramref name="kind"/>
    /// itself.</summary>
    private static HashSet<string> EveryFlow(
        BoundFunctionDecl function, PayloadKind kind, TaintContext ctx, LocalScope parameters, HashSet<BoundFunctionDecl> visiting)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in function.Parameters)
            if (parameters.TryGetTags(parameter.Name, out var own))
                tags.UnionWith(own);
        var roots = function.Checks.Select(check => (BoundNode)check.Rejects).ToList();
        if (function.Body is { } body)
            roots.Add(body);
        foreach (var node in roots.SelectMany(HirWalk.DescendantsAndSelf))
        {
            if (node is not BoundExpr value)
                continue;
            tags.UnionWith(InferExpressionTags(value, function, ctx, parameters));
            if (value is BoundCall call && AppliedCallee(call, ctx) is { } applied && visiting.Add(applied.Callee))
                foreach (var carried in PayloadFlow(applied.Callee, applied.Context, kind, visiting).Values)
                    tags.UnionWith(carried.Where(tag => !TryParseParamMarker(tag, out _, out _)));
        }
        return tags;
    }

    private static void CollectPayload(
        BoundBlock block, PayloadKind kind, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BoundLet let:
                    CollectValuePayload(let.Value, kind, function, ctx, locals, flow, reached);
                    locals.Bind(let.Name,
                        InferExpressionTags(let.Value, function, ctx, locals),
                        InferDirectTags(let.Value, function, ctx, locals),
                        LetType(let, function, ctx, locals));
                    break;
                case BoundEmit emit when kind == PayloadKind.Event:
                    reached.Add(emit.Syntax);
                    AddPayload(emit.Event, function, ctx, locals, flow);
                    break;
                case BoundReject reject when kind == PayloadKind.Rejection:
                    reached.Add(reject.Syntax);
                    AddPayload(reject.Error, function, ctx, locals, flow);
                    break;
                case BoundIf branch:
                    CollectPayload(branch.Then, kind, function, ctx, new LocalScope(locals), flow, reached);
                    if (branch.Else is { } otherwise)
                        CollectPayload(otherwise, kind, function, ctx, new LocalScope(locals), flow, reached);
                    break;
                case BoundReturn returned:
                    CollectValuePayload(returned.Value, kind, function, ctx, locals, flow, reached);
                    break;
                case BoundExpressionStatement expression:
                    CollectValuePayload(expression.Expression, kind, function, ctx, locals, flow, reached);
                    break;
            }
        }
    }

    /// <summary>The payloads in the arms of a <c>match</c> on one or more inputs that <paramref name="value"/> is.</summary>
    private static void CollectValuePayload(
        BoundExpr value, PayloadKind kind, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        switch (HirBinder.Unwrap(value))
        {
            case BoundMatch match:
                CollectMatchPayload(match, kind, function, ctx, locals, flow, reached);
                break;
            case BoundTable table:
                var columns = InferTableColumns(table, function, ctx, locals);
                foreach (var row in table.Rows)
                    CollectArmPayload(row.Result, kind, function, ctx, RowScope(columns, row, ctx, locals), flow, reached);
                break;
        }
    }

    private static void CollectMatchPayload(
        BoundMatch match, PayloadKind kind, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        var subject = InferMatchSubject(match, function, ctx, locals);
        foreach (var arm in match.Arms)
            CollectArmPayload(arm.Body, kind, function, ctx, ArmScope(subject, arm, ctx, locals), flow, reached);
    }

    private static void CollectArmPayload(
        BoundExpr body, PayloadKind kind, BoundFunctionDecl function, TaintContext ctx, LocalScope scope,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        switch (HirBinder.Unwrap(body))
        {
            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }:
                CollectValuePayload(inner, kind, function, ctx, scope, flow, reached);
                break;
            case BoundBlock { Form: BoundBlockForm.Block or BoundBlockForm.Statement } block:
                CollectPayload(block, kind, function, ctx, scope, flow, reached);
                break;
            case var value:
                CollectValuePayload(value, kind, function, ctx, scope, flow, reached);
                break;
        }
    }

    private static void AddPayload(
        BoundExpr value, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow)
    {
        switch (HirBinder.Unwrap(value))
        {
            case BoundRecord record when record.Written.CaseName is { Length: > 0 } caseName
                && PayloadCaseKey(record, caseName, ctx.Analysis) is { } recordCase:
                foreach (var field in record.Fields)
                    Add(flow, recordCase + "." + field.Path[0], InferExpressionTags(field.Value, function, ctx, locals));
                break;
            case BoundCall { Target: BoundVariantSymbol variant } call when PayloadCaseKey(variant.Owner, variant.Name) is { } callCase:
                foreach (var argument in call.Arguments)
                    Add(flow, callCase + ".*", InferExpressionTags(argument, function, ctx, locals));
                break;
            case var bare when BoundModule.SymbolOf(bare) is BoundVariantSymbol only
                && PayloadCaseKey(only.Owner, only.Name) is { } bareCase:
                Add(flow, bareCase + ".*", []);
                break;
            default:
                Add(flow, AnyPayload, InferExpressionTags(value, function, ctx, locals));
                break;
        }
    }

    private static void Add(Dictionary<string, HashSet<string>> flow, string key, IEnumerable<string> tags)
    {
        if (!flow.TryGetValue(key, out var carried))
            flow[key] = carried = new HashSet<string>(StringComparer.Ordinal);
        carried.UnionWith(tags);
    }
}
