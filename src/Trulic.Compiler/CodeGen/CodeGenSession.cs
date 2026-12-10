using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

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
    /// <paramref name="modules"/> or alone, to the core IR, and names its locals from it.</summary>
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

    /// <summary>A session for an expression emitted on its own: when a node of it needs the core IR, the expression is
    /// lowered as the value a function of its own returns.</summary>
    internal static CodeGenSession ForExpression(AstNode expression)
    {
        var session = new CodeGenSession();
        session._pendingCore = () =>
        {
            var function = new FunctionDecl(
                FunctionKind.Pure, "__Expression", [], TypeRef.Simple("Unit"), null, [], [], [],
                new Block([], expression, expression.Location), null, [], expression.Location);
            return CoreIr.CoreLowerer.Lower(Hir.HirBinder.Bind(
                new ModuleDecl(string.Empty, [], [function], null, expression.Location), []));
        };
        return session;
    }

    /// <summary>The core IR of the declaration <paramref name="name"/> of the module being emitted.</summary>
    internal T CoreDeclaration<T>(string name) where T : CoreIr.CoreDecl =>
        Core?.DeclarationsOf<T>().FirstOrDefault(declaration => string.Equals(declaration.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"'{name}' has no core IR in the module being emitted");

    /// <summary>Lowers <paramref name="module"/> to the core IR when the session has none yet, and names its locals.</summary>
    internal void Lower(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null)
    {
        if (Core is not null)
            return;
        UseCore(CoreIr.CoreLowerer.Lower(Hir.HirBinder.Bind(module, modules ?? [module])));
    }

    /// <summary>Emits from <paramref name="core"/>, naming each local as <see cref="CoreLocalNames"/> does.</summary>
    internal void UseCore(CoreIr.CoreModule core, CoreLocalNames? names = null)
    {
        Core = core;
        Expressions.SetLocalNames(names ?? CoreLocalNames.Of(core));
    }

    public BranchTableSession Branches { get; }

    private CoreIr.CoreModule? _core;
    private CoreNodes? _coreNodes;

    /// <summary>The core IR of the module being emitted.</summary>
    public CoreIr.CoreModule? Core
    {
        get => _core;
        set
        {
            _core = value;
            _coreNodes = null;
        }
    }

    private Func<CoreIr.CoreModule>? _pendingCore;

    /// <summary>The nodes of <see cref="Core"/> an expression emitter pairs with the syntax it writes.</summary>
    internal CoreNodes Nodes
    {
        get
        {
            if (Core is null && _pendingCore is { } lower)
                UseCore(lower());
            return _coreNodes ??= CoreNodes.Of(Core ?? throw new InvalidOperationException("the session emits no module's core IR"));
        }
    }

    /// <summary>Whether the session emits a module's core IR, lowered already or on first read.</summary>
    internal bool HasCore => Core is not null || _pendingCore is not null;

    public bool IsProductionEmit { get; set; }

    public bool KeepAllCheckParameters { get; set; }

    public CommonEmitContext Common { get; }

    public ExpressionEmitSession Expressions { get; }

    public TransitionEmitSession Transitions { get; }
}

/// <summary>The decisions, record updates and alias constructions of one module's core IR, keyed by the span of the
/// <c>match</c>, <c>table</c>, <c>with</c> or call each lowers. A node written once and lowered in more than one place, such as
/// an arrow a decorating block repeats, lowers alike in each, so the first one stands for it.</summary>
internal sealed class CoreNodes
{
    private readonly Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreDecision> _decisions;
    private readonly Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreRecordUpdate> _updates;
    private readonly Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreAliasCreate> _aliasCreates;

    private CoreNodes(
        Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreDecision> decisions,
        Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreRecordUpdate> updates,
        Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreAliasCreate> aliasCreates)
    {
        _decisions = decisions;
        _updates = updates;
        _aliasCreates = aliasCreates;
    }

    public static CoreNodes Of(CoreIr.CoreModule module)
    {
        var decisions = new Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreDecision>();
        var updates = new Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreRecordUpdate>();
        var aliasCreates = new Dictionary<(SourceLocation, SourceLocation?), CoreIr.CoreAliasCreate>();
        foreach (var node in CoreIr.CoreWalk.DescendantsAndSelf(module))
        {
            switch (node)
            {
                case CoreIr.CoreDecision decision when !decisions.ContainsKey(KeyOf(decision.Origin)):
                    decisions[KeyOf(decision.Origin)] = decision;
                    break;
                case CoreIr.CoreRecordUpdate update when !updates.ContainsKey(KeyOf(update.Origin)):
                    updates[KeyOf(update.Origin)] = update;
                    break;
                case CoreIr.CoreAliasCreate create when !aliasCreates.ContainsKey(KeyOf(create.Origin)):
                    aliasCreates[KeyOf(create.Origin)] = create;
                    break;
            }
        }
        return new CoreNodes(decisions, updates, aliasCreates);
    }

    /// <summary>The decision the <c>match</c> or <c>table</c> <paramref name="written"/> lowers to.</summary>
    public CoreIr.CoreDecision DecisionOf(AstNode written)
    {
        var kind = written switch
        {
            MatchExpr => CoreIr.CoreDecisionKind.Match,
            TableExpr => CoreIr.CoreDecisionKind.Table,
            _ => throw new ArgumentException($"a {written.GetType().Name} lowers to no decision", nameof(written)),
        };
        return _decisions.TryGetValue((written.Location, written.End), out var decision) && decision.Kind == kind
            ? decision
            : throw Missing(written);
    }

    /// <summary>The record update the <c>with</c> <paramref name="written"/> lowers to.</summary>
    public CoreIr.CoreRecordUpdate UpdateOf(WithExpr written) =>
        _updates.TryGetValue((written.Location, written.End), out var update) ? update : throw Missing(written);

    /// <summary>The names the arm or row <paramref name="index"/> of the <c>match</c> or <c>table</c>
    /// <paramref name="written"/> binds, from the branch its decision lowers it to.</summary>
    public IEnumerable<string> BinderNamesOf(AstNode written, int index) =>
        DecisionOf(written).Branches.FirstOrDefault(branch => branch.SourceIndex == index) is { } branch
            ? branch.Bindings.Select(binding => binding.Local.SourceName)
            : throw Missing(written);

    /// <summary>The alias construction the call <paramref name="written"/> lowers to, or null when it builds no alias.</summary>
    public CoreIr.CoreAliasCreate? AliasCreateOf(CallExpr written) =>
        _aliasCreates.TryGetValue((written.Location, written.End), out var create) ? create : null;

    private static (SourceLocation, SourceLocation?) KeyOf(CoreIr.CoreOrigin origin) => (origin.Location, origin.End);

    private static InvalidOperationException Missing(AstNode written) =>
        new($"the {written.GetType().Name} at {written.Location} has no core IR in the module being emitted");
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
