using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

internal static class TagArguments
{
    internal static IEnumerable<Diagnostic> Analyze(BoundModule module, HashSet<SourceLocation> errors)
    {
        var written = new HashSet<(SyntaxNode? Site, string Name)>();
        foreach (var (tag, attribute) in module.TagApplications())
        {
            if (!written.Add((tag.Syntax.Parent, tag.Name)))
                yield return new Diagnostic(DiagnosticCodes.DuplicateDeclaration,
                    $"The tag '@{tag.Name}' is written twice in one place. Write it once.",
                    DiagnosticSeverity.Error, tag.Location);
            if (module.ResolveTag(tag.Name) is not (_, { Fields.IsEmpty: false } declaration))
                continue;
            List<string>? missing = null;
            foreach (var field in declaration.Fields)
                if (!tag.Arguments.Any(a => a.Path is [var name, ..] && name == field.Name))
                    (missing ??= []).Add($"'{field.Name}'");
            if (missing is not null)
                yield return new Diagnostic(DiagnosticCodes.ConstructionMissingField,
                    $"Tag '@{tag.Name}' requires field{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)}.",
                    DiagnosticSeverity.Error, tag.Location);

            foreach (var argument in tag.Arguments)
            {
                if (argument.Path is not [var name]
                    || declaration.Fields.FirstOrDefault(field => field.Name == name) is not { } field
                    || errors.Any(location => RejectionHeads.ContainsLocation(argument, location)))
                    continue;
                var type = field.Type.Head;
                if (type is not ("String" or "Integer" or "Boolean"))
                    continue;
                if (field.Type.Type is { } slot && argument.Value.Type is { } actual
                    && ConversionLattice.Between(actual, slot, module.Analysis) is null)
                {
                    yield return new Diagnostic(DiagnosticCodes.ScalarSlotTypeMismatch,
                        $"Argument '{name}' of '@{tag.Name}' requires {type}, but this value has type {actual.Name.Format()}.",
                        DiagnosticSeverity.Error, argument.Value.Location);
                    continue;
                }
                if (!attribute)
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
