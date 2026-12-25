using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class GenericCheckVisibilityAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    private static readonly HashSet<string> ArithmeticOperators =
        new(StringComparer.Ordinal) { "+", "-", "*", "/", "%" };

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        return Analyze(HirBinder.Bind([module])[0]);
    }

    /// <summary>Reports each operation of a check that reads a type parameter's value, but not one that
    /// <paramref name="undeclared"/> places another report in, since no type has that member.</summary>
    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir, IReadOnlyCollection<SourceLocation>? undeclared = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<(Diagnostic Report, SourceLocation? End)>();
        foreach (var decl in hir.Declarations)
        {
            if (decl is not BoundRecordDecl record || record.TypeParameters.Length == 0 || record.Checks.Length == 0)
                continue;
            var kind = record is BoundEntityDecl ? "entity" : "shape";
            CheckDeclaration(kind, record, diagnostics);
        }
        return [.. diagnostics
            .Where(at => undeclared?.Any(other => Order(other, at.Report.Location) >= 0 && at.End is { } end && Order(other, end) < 0) != true)
            .Select(at => at.Report)];

        static int Order(SourceLocation left, SourceLocation right) => (left.Line, left.Column).CompareTo((right.Line, right.Column));
    }

    private static void CheckDeclaration(string kind, BoundRecordDecl record, List<(Diagnostic Report, SourceLocation? End)> diagnostics)
    {
        var typeParamSet = new HashSet<string>(record.TypeParameters, StringComparer.Ordinal);
        var opaqueFields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in record.Fields)
        {
            if (field.Type.Arity == 0 && typeParamSet.Contains(field.Type.Head))
                opaqueFields[field.Name] = field.Type.Head;
        }

        foreach (var check in record.Checks)
        {
            Walk(check.Condition, kind, record.Name, opaqueFields, diagnostics);
            Walk(check.Rejects, kind, record.Name, opaqueFields, diagnostics);
        }
    }

    private static void Walk(
        BoundNode? node,
        string kind,
        string declName,
        IReadOnlyDictionary<string, string> opaqueFields,
        List<(Diagnostic Report, SourceLocation? End)> diagnostics)
    {
        if (node is null)
            return;

        switch (node)
        {
            case BoundConversion conv:
                Walk(conv.Operand, kind, declName, opaqueFields, diagnostics);
                return;

            case BoundBinary bin when OrderingOperators.Contains(bin.Operator):
                if ((TypeParamOf(bin.Left, declName, opaqueFields) ?? TypeParamOf(bin.Right, declName, opaqueFields)) is { } ordParam)
                    Report(kind, declName, bin, $"ordering operator `{bin.Operator}`", ordParam, diagnostics);
                Walk(bin.Left, kind, declName, opaqueFields, diagnostics);
                Walk(bin.Right, kind, declName, opaqueFields, diagnostics);
                return;

            case BoundBinary bin when ArithmeticOperators.Contains(bin.Operator):
                if ((TypeParamOf(bin.Left, declName, opaqueFields) ?? TypeParamOf(bin.Right, declName, opaqueFields)) is { } arithParam)
                    Report(kind, declName, bin, $"arithmetic operator `{bin.Operator}`", arithParam, diagnostics);
                Walk(bin.Left, kind, declName, opaqueFields, diagnostics);
                Walk(bin.Right, kind, declName, opaqueFields, diagnostics);
                return;

            case BoundIndex idx:
                if (TypeParamOf(idx.Collection, declName, opaqueFields) is { } idxParam)
                    Report(kind, declName, idx, "indexing", idxParam, diagnostics);
                Walk(idx.Collection, kind, declName, opaqueFields, diagnostics);
                Walk(idx.Index, kind, declName, opaqueFields, diagnostics);
                return;

            case BoundCall call:
            {
                var callee = HirBinder.Unwrap(call.Callee);
                if (callee is BoundMemberAccess member)
                {
                    if (TypeParamOf(member.Object, declName, opaqueFields) is { } callParam)
                        Report(kind, declName, call, $"member operation `.{member.Member}`", callParam, diagnostics);
                    Walk(member.Object, kind, declName, opaqueFields, diagnostics);
                }
                else if (callee is BoundPath { Parts.Length: >= 2 } path)
                {
                    if (opaqueFields.TryGetValue(path.Parts[0], out var qtParam))
                        Report(kind, declName, call, $"member operation `.{path.Parts[path.Parts.Length - 1]}`", qtParam, diagnostics);
                }
                else
                {
                    Walk(callee, kind, declName, opaqueFields, diagnostics);
                }
                foreach (var arg in call.Arguments)
                    Walk(arg, kind, declName, opaqueFields, diagnostics);
                return;
            }

            case BoundMemberAccess member:
                if (TypeParamOf(member.Object, declName, opaqueFields) is { } memberParam)
                    Report(kind, declName, member, $"member access `.{member.Member}`", memberParam, diagnostics);
                Walk(member.Object, kind, declName, opaqueFields, diagnostics);
                return;

            case BoundPath { Parts.Length: >= 2 } qualified
                when opaqueFields.TryGetValue(qualified.Parts[0], out var qualifiedParam):
                Report(kind, declName, qualified, $"member access `.{qualified.Parts[1]}`", qualifiedParam, diagnostics);
                return;
        }

        foreach (var child in HirWalk.Children(node))
            if (child is not (BoundTypeRef or BoundTag))
                Walk(child, kind, declName, opaqueFields, diagnostics);
    }

    private static string? TypeParamOf(
        BoundExpr expr, string declName, IReadOnlyDictionary<string, string> opaqueFields)
    {
        expr = HirBinder.Unwrap(expr);
        if (expr.Type?.Identity is BoundTypeIdentity.TypeParameter param
            && string.Equals(param.DeclarationName, declName, StringComparison.Ordinal))
        {
            return param.Name;
        }
        if (expr is BoundFieldReference { Name: var name } && opaqueFields.TryGetValue(name, out var fieldParam))
            return fieldParam;
        return null;
    }

    private static void Report(
        string kind, string declName, BoundNode at, string operation, string typeParam, List<(Diagnostic Report, SourceLocation? End)> diagnostics)
    {
        var rendered = Formatter.FormatExpression(Mutation.AstShape.Format(at));
        diagnostics.Add((new Diagnostic(
            DiagnosticCodes.TypeParamCheckOperation,
            $"{kind} '{declName}' applies {operation} to a value of type parameter "
                + $"'{typeParam}' in `{rendered}`; a type-parameter value is opaque — only type-agnostic "
                + "operations (equality, and container operations like `.Length` whose result is "
                + "type-parameter-free) are allowed, not ordering, arithmetic, member access, or indexing",
            DiagnosticSeverity.Error,
            at.Location)
        {
            Help = "generic envelopes are data, not logic (§3.9.1): a check may not assume a capability "
                + "the type parameter is not known to have. Constrain the operation to a concrete field "
                + "type, or move the logic to a function over a concrete instantiation.",
        }, at.End));
    }
}
