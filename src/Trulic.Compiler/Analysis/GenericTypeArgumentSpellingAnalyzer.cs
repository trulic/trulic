using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A value of a generic shape or entity names its type arguments where it is
/// built (#700, TRULIC2145): an <c>example</c> after its name
/// (<c>example One: Box&lt;Integer&gt;</c>) and a construction after its type
/// (<c>Box&lt;Integer&gt; { … }</c>). Nothing infers them, so the bare name
/// reached the host as CS0305. An example's annotation must name its own
/// declaration with that declaration's arity. A construction names the
/// shape or entity it builds, never an alias over one (TRULIC2148).
/// </summary>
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

        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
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
        if (node is ConstructExpr { Type.TypeArgs.Count: 0 } construct
            && analysis.ConstructType(construct.Type) is { } bound
            && analysis.DeclarationOf(bound) is { Arity: > 0 } owner
            && Describe(owner.Declaration) is var (kind, declared))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentsNotSpelled,
                $"A construction of the generic {kind} `{declared}` does not spell its type arguments. "
                + $"Write `{construct.Type.Name}<...> {{ ... }}`, with one type argument for each type parameter.",
                DiagnosticSeverity.Error,
                construct.Location));
        }

        // A construction through an alias reached the host as the alias
        // wrapper called with its base's fields (#1205); the alias call
        // builds the base first.
        if (node is ConstructExpr aliased
            && analysis.ConstructType(aliased.Type) is { } named
            && analysis.DeclarationOf(named)?.Declaration is TypeAliasDecl alias
            && analysis.ResolvedDeclarationOf(named)?.Declaration is ShapeDecl or EntityDecl
            && analysis.ResolveBaseType(named)?.Base is { } built)
        {
            // The remedy builds the shape or entity at the end of the chain,
            // since a construction through the alias's own base may be one too.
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

    /// <summary>
    /// Whether a value of <paramref name="value"/> positively cannot fill a
    /// <paramref name="slot"/> of the same generic shape or entity because a
    /// type argument differs (TRULIC2146). Built-in arguments that emit one C#
    /// type agree, an alias argument agrees only with itself, and a type
    /// parameter declines.
    /// </summary>
    internal static bool InstantiationsDisagree(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        value.TypeArguments.Count > 0
        && Equals(value.Identity, slot.Identity)
        && value.TypeArguments.Count == slot.TypeArguments.Count
        && analysis.DeclarationOf(slot)?.Declaration is ShapeDecl or EntityDecl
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
        // An argument still open is judged where it is closed. An alias is not
        // transparent here: each `type X: Base` emits its own host type, so a
        // `Box<Qty>` is no `Box<Integer>` in C# and the identities decide.
        if (value.Identity is BoundTypeIdentity.TypeParameter || slot.Identity is BoundTypeIdentity.TypeParameter)
            return false;
        // Two built-ins agree only when they emit one C# type (`Integer` and
        // `Int64` are both `long`); a generic type converts to no other
        // instantiation of itself, so slot acceptance does not reach here.
        if (value.Identity is BoundTypeIdentity.BuiltIn { Name: var valueName }
            && slot.Identity is BoundTypeIdentity.BuiltIn { Name: var slotName })
        {
            return !string.Equals(CommonEmitter.MapType(valueName), CommonEmitter.MapType(slotName), StringComparison.Ordinal);
        }
        return true;
    }

    private static (string Kind, string Declared)? Describe(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => ("shape", Declared(shape.Name, shape.TypeParams)),
        EntityDecl entity => ("entity", Declared(entity.Name, entity.TypeParams)),
        _ => null,
    };

    private static string Declared(string name, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? name : $"{name}<{string.Join(", ", typeParams)}>";

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 type {noun}" : $"{count} type {noun}s";
}
