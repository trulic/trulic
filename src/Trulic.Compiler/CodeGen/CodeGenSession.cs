using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal sealed class CodeGenSession
{
    public CodeGenSession(
        BranchTableSession? branches = null,
        bool isProductionEmit = false,
        bool keepAllCheckParameters = false)
    {
        Branches = branches ?? new BranchTableSession();
        IsProductionEmit = isProductionEmit;
        KeepAllCheckParameters = keepAllCheckParameters;
        Common = new CommonEmitContext(this);
        Expressions = new ExpressionEmitSession(this);
        Transitions = new TransitionEmitSession(this);
    }

    public BranchTableSession Branches { get; }

    public bool IsProductionEmit { get; set; }

    public bool KeepAllCheckParameters { get; set; }

    public CommonEmitContext Common { get; }

    public ExpressionEmitSession Expressions { get; }

    public TransitionEmitSession Transitions { get; }
}

internal sealed class CommonEmitContext
{
    internal static readonly CommonEmitContext Empty = new(session: null);

    private readonly CodeGenSession? _session;
    private Analysis.ModuleAnalysis? _typeAnalysis;
    private IReadOnlyDictionary<string, string>? _typeNamespaces;
    private bool _qualifyCurrentModuleTypes;
    private IReadOnlyCollection<string>? _memberNames;
    private IReadOnlyDictionary<string, string>? _tagTypeNames;
    private (string Declaration, IReadOnlyDictionary<string, string> Names)? _emittedTypeParameters;
    private IReadOnlyCollection<string>? _namesOwnedInCSharp;

    public CommonEmitContext(CodeGenSession? session)
    {
        _session = session;
    }

    internal Analysis.ModuleAnalysis? TypeAnalysis => _typeAnalysis;

    internal IDisposable EmittingTypeParameters(string declaration, IReadOnlyDictionary<string, string> names)
    {
        var previous = _emittedTypeParameters;
        _emittedTypeParameters = (declaration, names);
        return new TypeParameterScope(this, previous);
    }

    private sealed class TypeParameterScope(
        CommonEmitContext owner,
        (string, IReadOnlyDictionary<string, string>)? previous) : IDisposable
    {
        public void Dispose() => owner._emittedTypeParameters = previous;
    }

    private string EmittedTypeParameter(Analysis.BoundTypeIdentity.TypeParameter parameter) =>
        _emittedTypeParameters is { } scope
        && string.Equals(scope.Declaration, parameter.DeclarationName, StringComparison.Ordinal)
            ? GenericParameterEmission.Emitted(scope.Names, parameter.Name)
            : parameter.Name;

    internal void SetTagTypeNames(IReadOnlyDictionary<string, string>? names) =>
        _tagTypeNames = names;

    internal bool MemberHides(string name) => _memberNames?.Contains(name) == true;

    internal void SetTypeAnalysis(
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, string>? typeNamespaces = null,
        bool qualifyCurrentModuleTypes = false,
        IReadOnlyCollection<string>? memberNames = null)
    {
        _typeAnalysis = analysis;
        _typeNamespaces = typeNamespaces;
        _qualifyCurrentModuleTypes = qualifyCurrentModuleTypes;
        _memberNames = memberNames;
    }

    internal void SetBuiltInNamesOwnedInCSharp(IReadOnlyCollection<string>? names) =>
        _namesOwnedInCSharp = names;

    private bool OwnsANameThisTierMapped(string name) =>
        _namesOwnedInCSharp is { } owned
        && owned.Contains(name)
        && CommonEmitter.NamesThisTierMapped.Contains(name);

    internal string MapType(string trulicType)
    {
        if (OwnsANameThisTierMapped(trulicType))
            return trulicType;
        return CommonEmitter.MapTypeBuiltIn(trulicType);
    }

    internal string? StringLiteralHostType(string? trulicType) =>
        trulicType is not null && CommonEmitter.HasStringLiteralScalar(trulicType)
            ? MapType(trulicType)
            : null;

    internal string ResolveType(TypeRef typeRef, EmitContext? context = null) =>
        ResolveType(typeRef, context, qualifyUserHead: null);

    internal string ResolveType(
        TypeRef typeRef, EmitContext? context, Func<string, string?>? qualifyUserHead)
    {
        string Recurse(TypeRef t) => ResolveType(t, context, qualifyUserHead);

        if (_typeAnalysis?.BindType(typeRef) is { } bound)
        {
            return RenderBoundType(bound, moduleName =>
                _typeNamespaces is not null
                && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                    ? resolved
                    : null,
                _qualifyCurrentModuleTypes,
                qualifyUserHead);
        }

        if (typeRef.Name == "Option" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.Option}<{Recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Result" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.Result}<{Recurse(typeRef.TypeArgs[0])}, {Recurse(typeRef.TypeArgs[1])}>";

        if (typeRef.Name == "List" && typeRef.TypeArgs.Count == 1)
            return $"{EmittedTypeNames.TrulicList}<{Recurse(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Map" && typeRef.TypeArgs.Count == 2)
            return $"{EmittedTypeNames.TrulicMap}<{Recurse(typeRef.TypeArgs[0])}, {Recurse(typeRef.TypeArgs[1])}>";

        var baseName = MapType(typeRef.Name);
        if (context is not null && context.TraitNames.Contains(typeRef.Name))
            baseName = EmittedTypeNames.ForTrait(typeRef.Name);
        if (qualifyUserHead?.Invoke(typeRef.Name) is { } qualified)
            baseName = qualified;

        if (typeRef.TypeArgs.Count > 0)
        {
            var args = string.Join(", ", typeRef.TypeArgs.Select(Recurse));
            return $"{baseName}<{args}>";
        }

        return baseName;
    }

    internal string ResolveTypeName(string name) => ResolveType(TypeRef.Simple(name));

    internal string ResolveType(Analysis.BoundType bound) =>
        RenderBoundType(bound, moduleName =>
            _typeNamespaces is not null
            && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            _qualifyCurrentModuleTypes,
            qualifyUserHead: null);

    internal TypeRef? ResolveMemberType(TypeRef ownerType, string memberName)
    {
        var owner = _typeAnalysis?.BindType(ownerType);
        return owner is null ? null : _typeAnalysis!.MemberTypeOf(owner, memberName)?.Type;
    }

    internal void AddAliasReachableDeclaredTypeNames(
        IDictionary<string, string> names, TypeRef aliasType)
    {
        if (_typeAnalysis?.BindType(aliasType) is not { } bound)
            return;

        void Add(Analysis.BoundType type)
        {
            if (type.Identity is Analysis.BoundTypeIdentity.Declared declared
                && !names.ContainsKey(declared.Name))
            {
                names[declared.Name] = ResolveDeclaredTypeName(declared.ModuleName, declared.Name);
            }
            foreach (var argument in type.TypeArguments)
                Add(argument);
        }

        Add(bound);
        if (_typeAnalysis.ResolveBaseType(bound) is { } resolved)
        {
            foreach (var hop in resolved.AliasPath)
                Add(hop);
            Add(resolved.Base);
        }
    }

    internal string ResolveDeclaredTypeName(string moduleName, string name)
    {
        if (string.Equals(moduleName, Analysis.VariantDomains.BuiltInModule, StringComparison.Ordinal))
            return MapType(name);
        var emittedName = name;
        if (_typeNamespaces is not null && _typeNamespaces.TryGetValue(moduleName, out var resolved))
            return $"global::{resolved}.{emittedName}";
        return $"global::{moduleName}.{emittedName}";
    }

    internal string ResolveEmissionTypeName(string moduleName, string name) =>
        !_qualifyCurrentModuleTypes
        && string.Equals(moduleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal)
            ? ResolveTypeName(name)
            : ResolveDeclaredTypeName(moduleName, name);

    internal string SpellBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace) =>
        RenderBoundType(type, declaringNamespace, qualifyCurrentModule: true, qualifyUserHead: null);

    internal string SpellBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace,
        Func<string, string?>? substituteTypeParameter) =>
        RenderBoundType(type, declaringNamespace, qualifyCurrentModule: true, substituteTypeParameter);

    private string RenderBoundType(
        Analysis.BoundType type,
        Func<string, string?> declaringNamespace,
        bool qualifyCurrentModule,
        Func<string, string?>? qualifyUserHead)
    {
        string Recurse(Analysis.BoundType argument) =>
            RenderBoundType(argument, declaringNamespace, qualifyCurrentModule, qualifyUserHead);

        var arguments = type.TypeArguments.Count == 0
            ? string.Empty
            : $"<{string.Join(", ", type.TypeArguments.Select(Recurse))}>";
        return type.Identity switch
        {
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" }
                when type.TypeArguments.Count == 1 => $"{EmittedTypeNames.Option}<{Recurse(type.TypeArguments[0])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedTypeNames.Result}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }
                when type.TypeArguments.Count == 1 => $"{EmittedTypeNames.TrulicList}<{Recurse(type.TypeArguments[0])}>",
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedTypeNames.TrulicMap}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            // A map's entry lowers to the host pair (MapEntry).
            Analysis.BoundTypeIdentity.BuiltIn { Name: Analysis.MapEntry.TypeName }
                when type.TypeArguments.Count == 2 =>
                $"{EmittedFrameworkTypeNames.KeyValuePair}<{Recurse(type.TypeArguments[0])}, {Recurse(type.TypeArguments[1])}>",
            Analysis.BoundTypeIdentity.BuiltIn builtIn =>
                MapType(builtIn.Name) + arguments,
            Analysis.BoundTypeIdentity.Declared declared =>
                RenderDeclaredType(type, declared, arguments, declaringNamespace, qualifyCurrentModule, qualifyUserHead),
            Analysis.BoundTypeIdentity.TypeParameter parameter =>
                (qualifyUserHead?.Invoke(parameter.Name) ?? EmittedTypeParameter(parameter)) + arguments,
            Analysis.BoundTypeIdentity.Case @case =>
                RenderBoundType(
                    type with
                    {
                        Type = new TypeRef(@case.UnionName, type.Type.TypeArgs, type.Type.Location),
                        Identity = new Analysis.BoundTypeIdentity.Declared(@case.ModuleName, @case.UnionName),
                    },
                    declaringNamespace, qualifyCurrentModule, qualifyUserHead) + ".Variants." + @case.CaseName,
            _ => throw new InvalidOperationException("Unknown bound type identity."),
        };
    }

    private string RenderDeclaredType(
        Analysis.BoundType type,
        Analysis.BoundTypeIdentity.Declared declared,
        string arguments,
        Func<string, string?> declaringNamespace,
        bool qualifyCurrentModule,
        Func<string, string?>? qualifyUserHead)
    {
        var emittedName = _typeAnalysis?.DeclarationOf(type)?.Declaration is TraitDecl
                ? EmittedTypeNames.ForTrait(declared.Name)
                : declared.Name;
        var isCurrentModule = string.Equals(
            declared.ModuleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal);
        if (!qualifyCurrentModule && isCurrentModule && _memberNames?.Contains(emittedName) != true)
            return (qualifyUserHead?.Invoke(declared.Name) ?? emittedName) + arguments;

        var targetNamespace = declaringNamespace(declared.ModuleName) ?? declared.ModuleName;
        return $"global::{targetNamespace}.{emittedName}{arguments}";
    }

    internal string EmitFieldTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "property");

    internal string EmitParameterTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitTagAttributes(tags, tagDecls, "param");

    private string EmitTagAttributes(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls,
        string target)
    {
        if (tags.Count == 0) return "";
        var parts = new List<string>();
        foreach (var t in tags)
        {
            var trulicArgs = new List<string> { $"\"{t.Name}\"" };
            if (tagDecls != null && tagDecls.TryGetValue(t.Name, out var decl))
            {
                if (decl.Propagates)
                    trulicArgs.Add("Propagates = true");
                if (decl.Blocks.Count > 0)
                {
                    var blocksLiteral = string.Join(", ", decl.Blocks.Select(b => $"\"{b}\""));
                    trulicArgs.Add($"Blocks = new[] {{ {blocksLiteral} }}");
                }
            }
            parts.Add($"[{target}: {EmittedTypeNames.TrulicTagAttribute}({string.Join(", ", trulicArgs)})]");

            var attrName = _tagTypeNames is not null
                && _tagTypeNames.TryGetValue(t.Name, out var resolvedTag)
                    ? resolvedTag
                    : CommonEmitter.EscapeCSharpIdentifier(t.Name);
            if (t.Args.Count == 0)
                parts.Add($"[{target}: {attrName}]");
            else
            {
                IEnumerable<FieldAssignment> ordered =
                    tagDecls != null && tagDecls.TryGetValue(t.Name, out var tagDecl)
                        ? tagDecl.Fields
                            .Select(f => t.Args.FirstOrDefault(a =>
                                a.Path.Count == 1 && a.Path[0] == f.Name))
                            .Where(a => a is not null)
                            .Cast<FieldAssignment>()
                        : t.Args;
                var args = string.Join(", ",
                    ordered.Select(a => _session is not null
                        ? _session.Expressions.Emit(a.Value)
                        : ExpressionEmitter.Emit(a.Value)));
                parts.Add($"[{target}: {attrName}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }
}
