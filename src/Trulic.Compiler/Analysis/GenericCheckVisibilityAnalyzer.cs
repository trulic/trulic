using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class GenericCheckVisibilityAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(System.StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    private static readonly HashSet<string> ArithmeticOperators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%" };

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, module is null ? null : ModuleAnalysis.Build(module, [module]));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis? analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s when s.TypeParams.Count > 0 && s.Checks.Count > 0:
                    CheckDeclaration("shape", s.Name, s.TypeParams, s.Fields, s.Checks,
                        BoundOpaque(module, s, s.Name, analysis), diagnostics);
                    break;
                case EntityDecl e when e.TypeParams.Count > 0 && e.Checks.Count > 0:
                    CheckDeclaration("entity", e.Name, e.TypeParams, e.Fields, e.Checks,
                        BoundOpaque(module, e, e.Name, analysis), diagnostics);
                    break;
            }
        }
        return diagnostics;
    }

    private static Dictionary<(SourceLocation, SourceLocation?), string> BoundOpaque(
        ModuleDecl module, AstNode decl, string name, ModuleAnalysis? analysis)
    {
        var opaque = new Dictionary<(SourceLocation, SourceLocation?), string>();
        if (analysis is null) return opaque;
        foreach (var root in CodeRootEnumerator.Enumerate(module, decl, analysis.BuiltOver))
        {
            if (root.Kind is not (CodeRootKind.CheckCondition or CodeRootKind.TransitionGuard or CodeRootKind.RejectionPayload)) continue;
            foreach (var site in HirReader.After.Collect(root, analysis, node => node is BinaryExpr binary
                         && (OrderingOperators.Contains(binary.Operator)
                             || ArithmeticOperators.Contains(binary.Operator))))
            {
                var binary = (BinaryExpr)site.Node;
                foreach (var operand in new[] { binary.Left, binary.Right })
                {
                    if (HirReader.After.Read(
                            operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)
                        is { Identity: BoundTypeIdentity.TypeParameter parameter }
                        && parameter.DeclarationName == name)
                    {
                        opaque[(operand.Location, operand.End)] = parameter.Name;
                    }
                }
            }
        }
        return opaque;
    }

    private static void CheckDeclaration(
        string kind,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        Dictionary<(SourceLocation, SourceLocation?), string> boundOpaque,
        List<Diagnostic> diagnostics)
    {
        var typeParamSet = new HashSet<string>(typeParams, System.StringComparer.Ordinal);

        var opaque = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var elementContainers = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (IsBareTypeParam(field.Type, typeParamSet))
                opaque[field.Name] = field.Type.Name;
            else if (IsElementContainerOfTypeParam(field.Type, typeParamSet))
                elementContainers[field.Name] = field.Type.TypeArgs[0].Name;
        }

        if (opaque.Count == 0 && elementContainers.Count == 0 && boundOpaque.Count == 0)
            return;

        foreach (var check in checks)
        {
            var ctx = new Context(kind, name, elementContainers, boundOpaque, diagnostics);
            Walk(check.Condition, opaque, ctx);
            Walk(check.RejectsExpr, opaque, ctx);
        }
    }

    private sealed record Context(
        string Kind,
        string DeclName,
        IReadOnlyDictionary<string, string> ElementContainers,
        IReadOnlyDictionary<(SourceLocation, SourceLocation?), string> BoundOpaque,
        List<Diagnostic> Diagnostics);

    private static void Walk(AstNode? node, IReadOnlyDictionary<string, string> opaque, Context ctx)
    {
        if (node is null)
            return;

        switch (node)
        {
            case BinaryExpr bin when OrderingOperators.Contains(bin.Operator):
                ReportIfOpaque(ctx, node, $"ordering operator `{bin.Operator}`", bin.Left, bin.Right, opaque);
                Walk(bin.Left, opaque, ctx);
                Walk(bin.Right, opaque, ctx);
                return;

            case BinaryExpr bin when ArithmeticOperators.Contains(bin.Operator):
                ReportIfOpaque(ctx, node, $"arithmetic operator `{bin.Operator}`", bin.Left, bin.Right, opaque);
                Walk(bin.Left, opaque, ctx);
                Walk(bin.Right, opaque, ctx);
                return;

            case IndexExpr idx:
                if (OpaqueParam(idx.Collection, opaque) is { } idxParam)
                    Report(ctx, node, "indexing", idxParam);
                Walk(idx.Collection, opaque, ctx);
                Walk(idx.Index, opaque, ctx);
                return;

            case CallExpr { Target: MemberAccessExpr member } call:
                if (OpaqueParam(member.Object, opaque) is { } callParam)
                    Report(ctx, node, $"member operation `.{member.MemberName}`", callParam);
                Walk(member.Object, opaque, ctx);
                WalkCallArguments(call, ReceiverName(member.Object), opaque, ctx);
                return;

            case CallExpr { Target: QualifiedIdentifierExpr qt } call when qt.Parts.Count >= 2:
                if (opaque.TryGetValue(qt.Parts[0], out var qtCallParam))
                    Report(ctx, node, $"member operation `.{qt.Parts[^1]}`", qtCallParam);
                WalkCallArguments(call, qt.Parts[0], opaque, ctx);
                return;

            case MemberAccessExpr member:
                if (OpaqueParam(member.Object, opaque) is { } memberParam)
                    Report(ctx, node, $"member access `.{member.MemberName}`", memberParam);
                Walk(member.Object, opaque, ctx);
                return;

            case QualifiedIdentifierExpr qualified when qualified.Parts.Count >= 2
                    && opaque.TryGetValue(qualified.Parts[0], out var qualifiedParam):
                Report(ctx, node, $"member access `.{qualified.Parts[1]}`", qualifiedParam);
                return;
        }

        foreach (var child in AstWalk.Children(node))
            Walk(child, opaque, ctx);
    }

    private static void ReportIfOpaque(
        Context ctx, AstNode at, string operation, AstNode left, AstNode right,
        IReadOnlyDictionary<string, string> opaque)
    {
        if ((OpaqueParam(left, opaque) ?? OpaqueParam(right, opaque)
                ?? BoundParam(left, ctx) ?? BoundParam(right, ctx)) is { } param)
            Report(ctx, at, operation, param);
    }

    private static void WalkCallArguments(
        CallExpr call, string? receiverName, IReadOnlyDictionary<string, string> opaque, Context ctx)
    {
        foreach (var arg in call.Arguments)
        {
            if (arg is LambdaExpr lambda
                && receiverName is not null
                && ctx.ElementContainers.TryGetValue(receiverName, out var elementParam))
            {
                var extended = new Dictionary<string, string>(System.StringComparer.Ordinal);
                foreach (var kv in opaque)
                    extended[kv.Key] = kv.Value;
                extended[lambda.Parameter] = elementParam;
                Walk(lambda.Body, extended, ctx);
            }
            else
            {
                Walk(arg, opaque, ctx);
            }
        }
    }

    private static string? ReceiverName(AstNode receiver) =>
        receiver is IdentifierExpr id ? id.Name : null;

    private static string? OpaqueParam(AstNode node, IReadOnlyDictionary<string, string> opaque) =>
        node is IdentifierExpr id && opaque.TryGetValue(id.Name, out var param) ? param : null;

    private static string? BoundParam(AstNode node, Context ctx) =>
        ctx.BoundOpaque.TryGetValue((node.Location, node.End), out var param) ? param : null;

    private static bool IsBareTypeParam(TypeRef type, HashSet<string> typeParams) =>
        type.TypeArgs.Count == 0 && typeParams.Contains(type.Name);

    private static bool IsElementContainerOfTypeParam(TypeRef type, HashSet<string> typeParams) =>
        (type.Name is "List" or "Option")
        && type.TypeArgs.Count == 1
        && IsBareTypeParam(type.TypeArgs[0], typeParams);

    private static void Report(Context ctx, AstNode at, string operation, string typeParam)
    {
        var rendered = Formatter.FormatExpression(AstFragmentText.Expression(at));
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TypeParamCheckOperation,
            $"{ctx.Kind} '{ctx.DeclName}' applies {operation} to a value of type parameter "
                + $"'{typeParam}' in `{rendered}`; a type-parameter value is opaque — only type-agnostic "
                + "operations (equality, and container operations like `.Length` whose result is "
                + "type-parameter-free) are allowed, not ordering, arithmetic, member access, or indexing",
            DiagnosticSeverity.Error,
            at.Location)
        {
            Help = "generic envelopes are data, not logic (§3.9.1): a check may not assume a capability "
                + "the type parameter is not known to have. Constrain the operation to a concrete field "
                + "type, or move the logic to a function over a concrete instantiation.",
        });
    }
}
