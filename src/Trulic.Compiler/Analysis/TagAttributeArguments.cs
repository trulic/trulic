using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class TagAttributeArguments
{
    internal static IEnumerable<Diagnostic> Analyze(BoundModule module, HashSet<SourceLocation> errors)
    {
        foreach (var (tag, attribute) in module.DeclarationTags)
        {
            if (!attribute || tag.Arguments.IsEmpty || module.ResolveTag(tag.Name) is not { } declaration)
                continue;
            foreach (var argument in tag.Arguments)
            {
                if (argument.Path is not [var name]
                    || declaration.Fields.FirstOrDefault(field => field.Name == name) is not { } field
                    || errors.Any(location => RejectionHeads.ContainsLocation(argument, location)))
                    continue;
                var type = field.Type.Head;
                if (type is not ("String" or "Integer" or "Boolean"))
                    continue;
                var constant = Constant(module, argument.Value);
                if ((type, constant) is ("String", string) or ("Integer", long) or ("Boolean", bool))
                    continue;
                yield return new Diagnostic(DiagnosticCodes.TagAttributeConstant,
                    $"argument '{name}' of '@{tag.Name}' requires a constant of type {type} for a .NET attribute",
                    DiagnosticSeverity.Error, argument.Value.Location)
                {
                    Help = $"use a literal or an expression whose value fits {type}. Function calls are not allowed",
                };
            }
        }
    }

    // Check both arms before evaluation. A short circuit must not hide a call in an attribute.
    internal static object? Constant(BoundModule module, BoundExpr value) =>
        IsConstantExpression(value) && CoreJudge.For(module.Analysis).TryConstant(value, module, out var result)
            ? result : null;

    private static bool IsConstantExpression(BoundExpr value) => HirBinder.Unwrap(value) switch
    {
        BoundLiteral { Kind: LiteralKind.String or LiteralKind.Integer or LiteralKind.HexByte or LiteralKind.Boolean } => true,
        BoundUnary unary => IsConstantExpression(unary.Operand),
        BoundBinary binary => IsConstantExpression(binary.Left) && IsConstantExpression(binary.Right),
        BoundConditional conditional => IsConstantExpression(conditional.Condition)
            && IsConstantExpression(conditional.Then) && IsConstantExpression(conditional.Else),
        _ => false,
    };
}
