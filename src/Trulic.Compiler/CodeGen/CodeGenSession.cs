using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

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

    /// <summary>A session for an emitter called on its own: it lowers <paramref name="module"/>, read in
    /// <paramref name="modules"/> or alone, to the core IR.</summary>
    internal static CodeGenSession ForModule(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null)
    {
        var session = new CodeGenSession();
        session.Lower(module, modules);
        return session;
    }

    /// <summary>The session an emitter called on its own writes <paramref name="declarations"/> with:
    /// <paramref name="session"/> when given, else a new one, lowered with <paramref name="declarations"/> in a module
    /// of their own when it has no core IR yet.</summary>
    internal static CodeGenSession ForDeclarations(
        CodeGenSession? session, IReadOnlyList<AstNode> declarations, string? moduleName = null)
    {
        session ??= new CodeGenSession();
        session.Lower(new ModuleDecl(
            moduleName ?? string.Empty, [], declarations, null, declarations.Count > 0 ? declarations[0].Location : new SourceLocation(1, 1)));
        return session;
    }

    /// <summary>The core IR of the declaration <paramref name="name"/> of the module being emitted.</summary>
    internal T CoreDeclaration<T>(string name) where T : CoreIr.CoreDecl =>
        Core?.DeclarationsOf<T>().FirstOrDefault(declaration => string.Equals(declaration.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"'{name}' has no core IR in the module being emitted");

    /// <summary>The typed declaration <paramref name="name"/> of the module being emitted.</summary>
    internal T Declared<T>(string name) where T : Hir.BoundDecl =>
        Core?.Source.Declaration<T>(name)
        ?? throw new InvalidOperationException($"'{name}' has no typed declaration in the module being emitted");

    /// <summary>Lowers <paramref name="module"/> to the core IR when the session has none yet.</summary>
    internal void Lower(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null)
    {
        if (Core is not null)
            return;
        UseCore(CoreIr.CoreLowerer.Lower(Hir.HirBinder.Bind(module, modules ?? [module])));
    }

    /// <summary>Emits from <paramref name="core"/>.</summary>
    internal void UseCore(CoreIr.CoreModule core) => Core = core;

    public BranchTableSession Branches { get; }

    /// <summary>The core IR of the module being emitted.</summary>
    public CoreIr.CoreModule? Core { get; set; }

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
        && HostTypeMapping.NamesThisTierMapped.Contains(name);

    internal string MapType(string trulicType)
    {
        if (OwnsANameThisTierMapped(trulicType))
            return trulicType;
        return HostTypeMapping.MapTypeBuiltIn(trulicType);
    }

    internal string? StringLiteralHostType(string? trulicType) =>
        trulicType is not null && HostTypeMapping.HasStringLiteralScalar(trulicType)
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

        return HostTypeMapping.SpellType(typeRef, context, qualifyUserHead, Recurse, MapType);
    }

    /// <summary>The C# spelling of a typed type reference: the type it binds to, else its written spelling.</summary>
    internal string ResolveType(Hir.BoundTypeRef typeRef) =>
        _typeAnalysis is not null && typeRef.Type is { } bound ? ResolveType(bound) : ResolveType(typeRef.Written);

    /// <summary>The C# spelling of a typed type reference, each user type head qualified by
    /// <paramref name="qualifyUserHead"/>.</summary>
    internal string ResolveType(Hir.BoundTypeRef typeRef, EmitContext? context, Func<string, string?>? qualifyUserHead = null) =>
        _typeAnalysis is not null && typeRef.Type is { } bound
            ? RenderBoundType(bound, moduleName =>
                _typeNamespaces is not null
                && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                    ? resolved
                    : null,
                _qualifyCurrentModuleTypes,
                qualifyUserHead)
            : ResolveType(typeRef.Written, context, qualifyUserHead);

    internal string EmitFieldTagAttributes(
        System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitFieldTagAttributes([.. tags.Select(tag => tag.Written)], tagDecls);

    internal string EmitParameterTagAttributes(
        System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags,
        IReadOnlyDictionary<string, TagDecl>? tagDecls = null) =>
        EmitParameterTagAttributes([.. tags.Select(tag => tag.Written)], tagDecls);

    internal string ResolveTypeName(string name) => ResolveType(TypeRef.Simple(name));

    internal string ResolveType(Analysis.BoundType bound) =>
        RenderBoundType(bound, moduleName =>
            _typeNamespaces is not null
            && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            _qualifyCurrentModuleTypes,
            qualifyUserHead: null);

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
                    Analysis.BoundTypeOrigins.Derived(
                        type.Respelled(@case.UnionName, new Analysis.BoundTypeIdentity.Declared(@case.ModuleName, @case.UnionName)),
                        type),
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
                    : CSharpSpelling.EscapeCSharpIdentifier(t.Name);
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
                var args = string.Join(", ", ordered.Select(a => TagArgument(a.Value)));
                parts.Add($"[{target}: {attrName}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }

    /// <summary>A tag's argument, a constant of a <c>String</c>, <c>Integer</c> or <c>Boolean</c> field, written from the
    /// core IR of the module that applies the tag; outside one, only a literal is written.</summary>
    private string TagArgument(AstNode value)
    {
        if (_session?.Core is { Source: var module } && module.Expression(value) is { } bound)
            return _session.Expressions.Value(CoreIr.CoreLowerer.LowerValue(module, bound));
        return value switch
        {
            LiteralExpr { Kind: LiteralKind.String } text => $"\"{CSharpSpelling.EscapeStringLiteral(text.RawValue)}\"",
            LiteralExpr { Kind: LiteralKind.Boolean } truth => truth.RawValue.ToLowerInvariant(),
            LiteralExpr { Kind: LiteralKind.Integer } number => number.RawValue,
            UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer } negated } => "-" + negated.RawValue,
            _ => throw new InvalidOperationException(
                $"the tag argument at {value.Location} is written outside the core IR of the module that applies it"),
        };
    }
}
