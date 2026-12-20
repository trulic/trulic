using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

public static partial class TaintAnalyzer
{
    /// <summary>The payload fields of the events a row expects that a page hides. A key names a case of a union
    /// (<see cref="EventCaseKey"/>) and a field (<c>.Code</c>), every field of a case (<c>.*</c>), or every field of
    /// every event (<see cref="AnyEvent"/>). <paramref name="matched"/> holds the keys of the fields the function emits by name.
    /// A failed row can expect a value no emit produced, so a field outside them is hidden too.</summary>
    internal sealed class HiddenEventFields(HashSet<string> keys, HashSet<string> matched)
    {
        /// <summary>Whether the page hides <paramref name="field"/> of an event of the case <paramref name="caseKey"/>.
        /// A field the page cannot name is hidden.</summary>
        public bool Hides(string caseKey, string? field) =>
            field is null
            || keys.Contains(AnyEvent)
            || keys.Contains(caseKey + ".*")
            || keys.Contains(caseKey + "." + field)
            || !(matched.Contains(caseKey + ".*") || matched.Contains(caseKey + "." + field));
    }

    /// <summary>The case <paramref name="caseName"/> of the union that <paramref name="type"/> names or is a case of,
    /// with its module; null when the type is unresolved. Two unions can have a case of the same name.</summary>
    internal static string? EventCaseKey(BoundType? type, string caseName) => type?.Identity switch
    {
        BoundTypeIdentity.Case union => union.ModuleName + "|" + union.UnionName + "|" + union.CaseName,
        BoundTypeIdentity.Declared declared => declared.ModuleName + "|" + declared.Name + "|" + caseName,
        _ => null,
    };

    private const string AnyEvent = "*";

    /// <summary>The tags each payload field of the events <paramref name="function"/> emits can carry, by key of
    /// <see cref="HiddenEventFields"/>. An emit that the walk does not reach in its scope, and a call to a function
    /// that emits, can carry any value the function reads into any field.</summary>
    private static Dictionary<string, HashSet<string>> EmittedPayload(
        BoundFunctionDecl function, TaintContext ctx, HashSet<BoundFunctionDecl>? visiting = null)
    {
        var flow = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (function.Body is not { } body)
            return flow;
        visiting ??= new HashSet<BoundFunctionDecl>(SameSyntax.Instance) { function };
        var parameters = ParameterScope(function, ctx);
        var reached = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        CollectEmittedPayload(body, function, ctx, new LocalScope(parameters), flow, reached);
        var unscoped = HirWalk.DescendantsAndSelf(body).Any(node => node switch
        {
            BoundEmit emit => !reached.Contains(emit.Syntax),
            BoundCall { Target: BoundDeclarationSymbol callee } => ctx.Analysis.FunctionEmits(callee.Module, callee.Name)
                || (ctx.Analysis.FunctionIn(callee.Module, callee.Name) is { } declared
                    && ctx.Analysis.FunctionEmits(declared.Module.Name, declared.Name)),
            _ => false,
        });
        if (unscoped)
            Add(flow, AnyEvent, EveryFlow(function, body, ctx, parameters, visiting));
        return flow;
    }

    /// <summary>Every tag a value of <paramref name="function"/> can carry: each parameter, each value its body
    /// computes, and each protected value that a function it calls puts in an event itself.</summary>
    private static HashSet<string> EveryFlow(
        BoundFunctionDecl function, BoundBlock body, TaintContext ctx, LocalScope parameters, HashSet<BoundFunctionDecl> visiting)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in function.Parameters)
            if (parameters.TryGetTags(parameter.Name, out var own))
                tags.UnionWith(own);
        foreach (var node in HirWalk.DescendantsAndSelf(body))
        {
            if (node is not BoundExpr value)
                continue;
            tags.UnionWith(InferExpressionTags(value, function, ctx, parameters));
            if (value is BoundCall call && AppliedCallee(call, ctx) is { } applied && visiting.Add(applied.Callee))
                foreach (var carried in EmittedPayload(applied.Callee, applied.Context, visiting).Values)
                    tags.UnionWith(carried.Where(tag => !TryParseParamMarker(tag, out _, out _)));
        }
        return tags;
    }

    private static void CollectEmittedPayload(
        BoundBlock block, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BoundLet let:
                    locals.Bind(let.Name,
                        InferExpressionTags(let.Value, function, ctx, locals),
                        InferDirectTags(let.Value, function, ctx, locals),
                        LetType(let, function, ctx, locals));
                    break;
                case BoundEmit emit:
                    reached.Add(emit.Syntax);
                    AddEmitted(emit.Event, function, ctx, locals, flow);
                    break;
                case BoundIf branch:
                    CollectEmittedPayload(branch.Then, function, ctx, new LocalScope(locals), flow, reached);
                    if (branch.Else is { } otherwise)
                        CollectEmittedPayload(otherwise, function, ctx, new LocalScope(locals), flow, reached);
                    break;
                case BoundExpressionStatement expression when HirBinder.Unwrap(expression.Expression) is BoundMatch match:
                    CollectMatchPayload(match, function, ctx, locals, flow, reached);
                    break;
            }
        }
    }

    private static void CollectMatchPayload(
        BoundMatch match, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow, HashSet<SyntaxNode> reached)
    {
        var subject = InferMatchSubject(match, function, ctx, locals);
        foreach (var arm in match.Arms)
        {
            var scope = ArmScope(subject, arm, ctx, locals);
            switch (HirBinder.Unwrap(arm.Body))
            {
                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner }
                    when HirBinder.Unwrap(inner) is BoundMatch nested:
                    CollectMatchPayload(nested, function, ctx, scope, flow, reached);
                    break;
                case BoundBlock { Form: BoundBlockForm.Block or BoundBlockForm.Statement } body:
                    CollectEmittedPayload(body, function, ctx, scope, flow, reached);
                    break;
            }
        }
    }

    private static void AddEmitted(
        BoundExpr emitted, BoundFunctionDecl function, TaintContext ctx, LocalScope locals,
        Dictionary<string, HashSet<string>> flow)
    {
        switch (HirBinder.Unwrap(emitted))
        {
            case BoundRecord record when record.Written.CaseName is { Length: > 0 } caseName
                && EventCaseKey(record.Type, caseName) is { } recordCase:
                foreach (var field in record.Fields)
                    Add(flow, recordCase + "." + field.Path[0], InferExpressionTags(field.Value, function, ctx, locals));
                break;
            case BoundCall { Target: BoundVariantSymbol variant } call when EventCaseKey(variant.Owner, variant.Name) is { } callCase:
                foreach (var argument in call.Arguments)
                    Add(flow, callCase + ".*", InferExpressionTags(argument, function, ctx, locals));
                break;
            default:
                Add(flow, AnyEvent, InferExpressionTags(emitted, function, ctx, locals));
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
