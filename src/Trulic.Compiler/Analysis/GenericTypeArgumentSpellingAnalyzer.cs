using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal static class GenericTypeArgumentSpellingAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case ShapeDecl shape:
                    CheckExamples("shape", shape.Name, shape.TypeParams, shape.Examples, diagnostics);
                    break;
                case EntityDecl entity:
                    CheckExamples("entity", entity.Name, entity.TypeParams, entity.Examples, diagnostics);
                    break;
            }
        }

        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            CheckConstructions(root.Node, analysis, diagnostics);
        return diagnostics;
    }

    private static void CheckExamples(
        string kind,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<ExampleBlock> examples,
        List<Diagnostic> diagnostics)
    {
        var declared = Declared(name, typeParams);
        foreach (var example in examples)
        {
            var fix = typeParams.Count == 0
                ? $"Write `example {example.Name}: {name} {{ ... }}`, or leave the type out."
                : $"Write `example {example.Name}: {name}<...> {{ ... }}`, with one type argument for each type parameter.";
            string? message = example.Type switch
            {
                null when typeParams.Count > 0 =>
                    $"Example `{example.Name}` on the generic {kind} `{declared}` does not spell its type arguments. {fix}",
                { } type when type.Name != name =>
                    $"Example `{example.Name}` names the type `{type.Format()}`, but it is an example of the {kind} `{declared}`. {fix}",
                { } type when type.TypeArgs.Count != typeParams.Count =>
                    $"Example `{example.Name}` spells {Count(type.TypeArgs.Count, "argument")} for the {kind} `{declared}`, "
                    + $"which declares {(typeParams.Count == 0 ? "no type parameters" : Count(typeParams.Count, "parameter"))}. {fix}",
                _ => null,
            };
            if (message is not null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericTypeArgumentsNotSpelled,
                    message,
                    DiagnosticSeverity.Error,
                    example.Type?.Location ?? example.Location));
            }
        }
    }

    private static void CheckConstructions(AstNode node, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (node is ConstructExpr aliased
            && analysis.ConstructType(aliased.Type) is { } named
            && analysis.DeclarationOf(named)?.Declaration is TypeAliasDecl alias
            && analysis.ResolvedDeclarationOf(named)?.Declaration is ShapeDecl or EntityDecl
            && analysis.ResolveBaseType(named)?.Base is { } built)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConstructionThroughAlias,
                $"`{alias.Name}` is an alias of `{alias.BaseType.Format()}`, and a construction names the shape or "
                + $"entity it builds. Build the base and convert it: `{alias.Name}({built.Type.Format()} {{ ... }})`.",
                DiagnosticSeverity.Error,
                aliased.Location));
        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            CheckConstructions(child, analysis, diagnostics);
    }

    internal static bool InstantiationsDisagree(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(slot)?.Declaration is ShapeDecl or EntityDecl or UnionDecl
        && ArgumentsDisagree(value, slot);

    private static bool ArgumentsDisagree(BoundType value, BoundType slot)
    {
        if (Equals(value.Identity, slot.Identity))
        {
            if (value.TypeArguments.Count != slot.TypeArguments.Count)
                return false;
            for (var i = 0; i < value.TypeArguments.Count; i++)
                if (ArgumentsDisagree(value.TypeArguments[i], slot.TypeArguments[i]))
                    return true;
            return false;
        }
        if (value.Identity is BoundTypeIdentity.TypeParameter || slot.Identity is BoundTypeIdentity.TypeParameter)
            return false;
        if (value.Identity is BoundTypeIdentity.BuiltIn { Name: var valueName }
            && slot.Identity is BoundTypeIdentity.BuiltIn { Name: var slotName })
        {
            return !string.Equals(CommonEmitter.MapType(valueName), CommonEmitter.MapType(slotName), StringComparison.Ordinal);
        }
        return true;
    }

    private static string Declared(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 type {noun}" : $"{count} type {noun}s";
}
