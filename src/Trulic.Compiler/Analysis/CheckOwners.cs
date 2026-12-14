using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>An input of a <see cref="CheckOwner"/>: a function's parameter, the value of a checked type alias
/// (named <c>value</c>), or a field of a checked shape or entity. The type is the one written there.</summary>
public sealed record CheckOwnerInput(string Name, TypeRef Type, SourceLocation Location);

/// <summary>A function, or a checked type alias, shape or entity whose checks are read as one owner. Each
/// evaluates its checks over its <see cref="Inputs"/>. It reads the declaration as written, so a checked type
/// has no <see cref="Body"/> and is no function. <see cref="CheckOwners.Of"/> lists the owners of a module.</summary>
public sealed class CheckOwner
{
    private CheckOwner(string module, AstNode declaration, string name, Visibility visibility,
        IReadOnlyList<CheckClause> checks, IReadOnlyList<VerifyBlock> verifyBlocks, IReadOnlyList<CheckOwnerInput> inputs,
        string? target = null, SourceLocation? location = null)
    {
        Module = module;
        Declaration = declaration;
        Name = name;
        Visibility = visibility;
        Checks = checks;
        VerifyBlocks = verifyBlocks;
        Inputs = inputs;
        Target = target ?? (declaration is FunctionDecl ? module + "." + name : CheckOwners.CheckTarget(module, name));
        Location = location ?? declaration.Location;
    }

    /// <summary>The name of the module that declares the owner.</summary>
    public string Module { get; }

    /// <summary>The written declaration: a <see cref="FunctionDecl"/>, <see cref="TypeAliasDecl"/>,
    /// <see cref="ShapeDecl"/> or <see cref="EntityDecl"/>.</summary>
    public AstNode Declaration { get; }

    public string Name { get; }

    public Visibility Visibility { get; }

    /// <summary>The outcome owner key: <c>Module.Function</c> or <c>check:Module.Type</c>.</summary>
    public string Target { get; }

    public IReadOnlyList<CheckClause> Checks { get; }

    /// <summary>The verify blocks written on the declaration. A shape or an entity has none.</summary>
    public IReadOnlyList<VerifyBlock> VerifyBlocks { get; }

    public IReadOnlyList<CheckOwnerInput> Inputs { get; }

    /// <summary>The function, or null for a checked type.</summary>
    public FunctionDecl? Function => Declaration as FunctionDecl;

    public bool IsCheckedType => Declaration is not FunctionDecl;

    /// <summary>The function's body; null for a checked type and for a function without one.</summary>
    public Block? Body => Function?.Body;

    /// <summary>True when the owner runs logic a row can reach: a checked type, or a function with a body.</summary>
    public bool Evaluates => Function is not { Body: null };

    public SourceLocation Location { get; }

    /// <summary>The owner of <paramref name="function"/>, declared in the module named <paramref name="module"/>.</summary>
    public static CheckOwner OfFunction(string module, FunctionDecl function) =>
        new(module, function, function.Name, function.Visibility, function.Checks, function.VerifyBlocks,
            function.Params.Select(p => new CheckOwnerInput(p.Name, p.Type, p.Location)).ToArray());

    internal static CheckOwner OfTransition(string module, string name, SourceLocation location) =>
        new(module, Synthesis.NoSyntax, name, Visibility.Public, [], [], [], module + "." + name, location);

    internal static CheckOwner? OfType(string module, AstNode declaration) => declaration switch
    {
        TypeAliasDecl { Checks.Count: > 0 } alias => new(module, alias, alias.Name, alias.Visibility, alias.Checks,
            alias.VerifyBlocks, [new CheckOwnerInput("value", alias.BaseType, alias.Location)]),
        ShapeDecl { Checks.Count: > 0 } shape => new(module, shape, shape.Name, shape.Visibility, shape.Checks, [],
            shape.Fields.Select(f => new CheckOwnerInput(f.Name, f.Type, f.Location)).ToArray()),
        EntityDecl { Checks.Count: > 0 } entity => new(module, entity, entity.Name, entity.Visibility, entity.Checks, [],
            entity.Fields.Select(f => new CheckOwnerInput(f.Name, f.Type, f.Location)).ToArray()),
        _ => null,
    };
}

public static class CheckOwners
{
    public static string CheckTarget(string module, string name) => CallGraph.CheckNodeKey(module, name);

    public static string DeclarationTarget(string target) => target.StartsWith("check:", System.StringComparison.Ordinal) ? target.Substring(6) : target;

    public static string LocalTarget(string target) =>
        (target.StartsWith("check:", System.StringComparison.Ordinal) ? "check:" : "") + target.Substring(target.LastIndexOf('.') + 1);

    /// <summary>Each function of <paramref name="module"/>, and each type alias, shape and entity with checks, in
    /// declaration order.</summary>
    public static IEnumerable<CheckOwner> Of(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDecl function) yield return CheckOwner.OfFunction(module.Name, function);
            else if (CheckOwner.OfType(module.Name, declaration) is { } owner) yield return owner;
        }
    }

    /// <summary>Each function of <paramref name="module"/>, and each type alias, shape and entity with checks, in
    /// declaration order, read from typed IR.</summary>
    internal static IEnumerable<BoundCheckOwner> Of(BoundModule module) => BoundCheckOwner.Of(module);

    /// <summary>The check owner for <paramref name="declaration"/> in <paramref name="module"/>, or null when it is
    /// neither a function nor a type with checks.</summary>
    internal static BoundCheckOwner? OfDeclaration(string module, BoundDecl declaration) =>
        declaration is BoundFunctionDecl function
            ? BoundCheckOwner.OfFunction(module, function)
            : BoundCheckOwner.OfType(module, declaration);

    /// <summary>The outcome owner key of <paramref name="declaration"/> in <paramref name="module"/>:
    /// <c>Module.Function</c> or <c>check:Module.Type</c>.</summary>
    internal static string TargetOf(string module, BoundDecl declaration) =>
        declaration is BoundFunctionDecl ? module + "." + declaration.Name : CheckTarget(module, declaration.Name);
}
