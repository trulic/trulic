using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal sealed class CodeGenSession
{
    public CodeGenSession(
        BranchTableSession? branches = null,
        bool isProductionEmit = false,
        bool keepAllCheckParameters = false,
        bool foldDecorations = false,
        bool? emitVerificationBridge = null)
    {
        Branches = branches ?? new BranchTableSession();
        IsProductionEmit = isProductionEmit;
        EmitVerificationBridge = emitVerificationBridge ?? !isProductionEmit;
        KeepAllCheckParameters = keepAllCheckParameters;
        FoldDecorations = foldDecorations;
        Common = new CommonEmitContext(this);
        Expressions = new ExpressionEmitSession(this);
        Transitions = new TransitionEmitSession(this);
    }

    internal bool FoldDecorations { get; }

    /// <summary>A session for an emitter called on its own: it lowers <paramref name="module"/>, read in
    /// <paramref name="modules"/> or alone, to the core IR.</summary>
    internal static CodeGenSession ForModule(ParsedModule module, IReadOnlyList<ParsedModule>? modules = null)
    {
        var session = new CodeGenSession();
        session.Lower(module, modules);
        return session;
    }

    /// <summary>A session for an emitter called on its own over a pre-bound <paramref name="module"/>.</summary>
    internal static CodeGenSession ForModule(Hir.BoundModule module)
    {
        var session = new CodeGenSession();
        session.UseCore(CoreIr.CoreLowerer.Lower(module));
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
    internal void Lower(ParsedModule module, IReadOnlyList<ParsedModule>? modules = null)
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

    internal Config.TrulicProjectConfig? ProjectConfig { get; private set; }

    internal void SetProjectConfig(Config.TrulicProjectConfig? config) => ProjectConfig = config;

    internal bool IsExternalModule(string? moduleName) =>
        moduleName is not null
        && ProjectConfig is { } config
        && ((config.ReferenceBoundaries is not null && config.ReferenceBoundaries.ContainsKey(moduleName))
            || (config.ReferencePrefixes is not null && config.ReferencePrefixes.ContainsKey(moduleName)));

    internal void MarkRule(IndentedCodeWriter writer, string? owner, string key, bool question = false)
    {
        if (!IsProductionEmit) return;
        var host = owner is null ? "null" : $"\"{owner}\"";
        writer.WriteLine($"[{EmittedTypeNames.TrulicRuleAttribute}(\"{Core!.Source.Name}\", {host}, \"{key}\", {(question ? "true" : "false")})]");
    }

    public bool IsProductionEmit { get; set; }

    /// <summary>Whether verification-only construction bridges (<c>__VerifyNew</c>, <c>__VerifyWith</c>,
    /// <c>__VerifyCase_*</c>, guarded by <see cref="Trulic.Runtime.Internal.Verification.VerificationToken"/>)
    /// are emitted. Always false in <see cref="EmitMode.Production"/>; true whenever manifests are emitted
    /// (including mutation testing where branch instrumentation is omitted).</summary>
    public bool EmitVerificationBridge { get; set; }

    public bool KeepAllCheckParameters { get; set; }

    public CommonEmitContext Common { get; }

    public ExpressionEmitSession Expressions { get; }

    public TransitionEmitSession Transitions { get; }
    public string? FlowNamespace { get; set; }

    /// <summary>The tags that keep a value out of the text of the record or the case that holds it.</summary>
    public IReadOnlyCollection<string> RedactingTags { get; set; } = [];

    /// <summary>Whether the text of a value leaves out its field <paramref name="name"/>.</summary>
    public bool Hides(IEnumerable<Hir.BoundField> fields, string name) =>
        fields.Any(field => field.Name == name && Hides(field.Tags));

    /// <summary>Whether <paramref name="tags"/> keep the value they stand on out of a text.</summary>
    public bool Hides(IEnumerable<Hir.BoundTag> tags) => tags.Any(tag => RedactingTags.Contains(tag.Site));
}

internal sealed class CommonEmitContext
{
    internal static readonly CommonEmitContext Empty = new(session: null);

    private readonly CodeGenSession? _session;
    private Analysis.ModuleAnalysis? _typeAnalysis;
    private IReadOnlyDictionary<string, string>? _typeNamespaces;
    private bool _qualifyCurrentModuleTypes;
    private IReadOnlyCollection<string>? _memberNames;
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

    /// <summary>The C# spelling of a typed type reference: the type it names, else its written spelling.</summary>
    internal string ResolveType(Hir.BoundTypeRef typeRef) => ResolveType(typeRef, context: null);

    /// <summary>The C# spelling of a typed type reference, each user type head qualified by
    /// <paramref name="qualifyUserHead"/>: the type it names, else its written spelling.</summary>
    internal string ResolveType(Hir.BoundTypeRef typeRef, EmitContext? context, Func<string, string?>? qualifyUserHead = null)
    {
        if (_typeAnalysis?.TypeNamedBy(typeRef) is { } bound)
        {
            return RenderBoundType(bound, moduleName =>
                _typeNamespaces is not null
                && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                    ? resolved
                    : null,
                _qualifyCurrentModuleTypes,
                qualifyUserHead);
        }

        return HostTypeMapping.SpellType(
            typeRef, context, qualifyUserHead, argument => ResolveType(argument, context, qualifyUserHead), MapType);
    }

    internal string EmitFieldTagAttributes(
        System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags) =>
        EmitTagAttributes(tags, "property");

    internal string EmitParameterTagAttributes(
        System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags) =>
        EmitTagAttributes(tags, "param");

    /// <summary>The C# spelling of the type the bare name <paramref name="name"/> names: the type it binds to, else the
    /// name mapped as a built-in, or as the interface of a trait of <paramref name="context"/>.</summary>
    internal string ResolveTypeName(string name, EmitContext? context = null) =>
        _typeAnalysis?.BindTypeNamed(name) is { } bound ? ResolveType(bound)
        : context is not null && context.TraitNames.Contains(name) ? EmittedTypeNames.ForTrait(name)
        : MapType(name);

    /// <summary>The C# spelling of a type written where no typed IR reaches, such as a hop of an alias chain or the
    /// declared type of a row slot: the type it binds to, else its written spelling.</summary>
    internal string ResolveWrittenType(
        Analysis.TypeName typeName, EmitContext? context = null, Func<string, string?>? qualifyUserHead = null)
    {
        if (BindTypeName(typeName) is { } bound)
        {
            return RenderBoundType(bound, moduleName =>
                _typeNamespaces is not null
                && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                    ? resolved
                    : null,
                _qualifyCurrentModuleTypes,
                qualifyUserHead);
        }

        return HostTypeMapping.SpellType(
            typeName, context, qualifyUserHead, argument => ResolveWrittenType(argument, context, qualifyUserHead), MapType);
    }

    private Analysis.BoundType? BindTypeName(Analysis.TypeName typeName)
    {
        if (_typeAnalysis?.BindTypeNamed(typeName.Head) is not { } head)
            return null;
        if (typeName.Arguments.Count == 0)
            return head;
        var arguments = new List<Analysis.BoundType>(typeName.Arguments.Count);
        foreach (var argument in typeName.Arguments)
        {
            if (BindTypeName(argument) is not { } boundArgument)
                return null;
            arguments.Add(boundArgument);
        }
        return Analysis.BoundTypeOrigins.Derived(
            Analysis.BoundType.Made(head.Name.Head, head.Identity, arguments, head.Location), head);
    }

    /// <summary>The C# spelling of a type written where no typed IR reaches, such as a hop of an alias chain:
    /// the type it binds to, else its written spelling.</summary>
    internal string ResolveWrittenType(
        Analysis.WrittenType writtenType, EmitContext? context = null, Func<string, string?>? qualifyUserHead = null) =>
        ResolveWrittenType(writtenType.Name, context, qualifyUserHead);

    internal string ResolveType(Analysis.BoundType bound) =>
        RenderBoundType(bound, moduleName =>
            _typeNamespaces is not null
            && _typeNamespaces.TryGetValue(moduleName, out var resolved)
                ? resolved
                : null,
            _qualifyCurrentModuleTypes,
            qualifyUserHead: null);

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
                when type.TypeArguments.Count == 1 => EmittedTypeNames.Option + arguments,
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" }
                when type.TypeArguments.Count == 2 =>
                EmittedTypeNames.Result + arguments,
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Set" }
                when type.TypeArguments.Count == 1 => EmittedTypeNames.TrulicSet + arguments,
            Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }
                when type.TypeArguments.Count == 1 => EmittedTypeNames.TrulicList + arguments,
            Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }
                when type.TypeArguments.Count == 2 =>
                EmittedTypeNames.TrulicMap + arguments,
            // A map's entry lowers to the host pair (MapEntry).
            Analysis.BoundTypeIdentity.BuiltIn { Name: Analysis.MapEntry.TypeName }
                when type.TypeArguments.Count == 2 =>
                EmittedFrameworkTypeNames.KeyValuePair + arguments,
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
        var emittedName = _typeAnalysis?.DeclarationOf(type)?.Kind == Analysis.TypeDeclarationKind.Trait
                ? EmittedTypeNames.ForTrait(declared.Name)
                : declared.Name;
        var isCurrentModule = string.Equals(
            declared.ModuleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal);
        if (!qualifyCurrentModule && isCurrentModule && _memberNames?.Contains(emittedName) != true)
            return (qualifyUserHead?.Invoke(declared.Name) ?? emittedName) + arguments;

        var targetNamespace = declaringNamespace(declared.ModuleName) ?? declared.ModuleName;
        return $"global::{targetNamespace}.{emittedName}{arguments}";
    }

    private string EmitTagAttributes(
        System.Collections.Immutable.ImmutableArray<Hir.BoundTag> tags,
        string target)
    {
        if (tags.Length == 0) return "";
        var parts = new List<string>();
        var module = _session?.Core?.Source;
        foreach (var written in tags)
        {
            var application = module?.TagAsWritten(written);
            var scope = application?.Scope;
            var t = application?.Tag ?? written;
            var trulicArgs = new List<string> { $"\"{t.Name}\"" };
            var resolved = scope?.ResolveTag(t.Name);
            var decl = resolved?.Declaration;
            if (decl is not null)
            {
                if (decl.Propagates)
                    trulicArgs.Add("Propagates = true");
                if (decl.Redacts)
                    trulicArgs.Add("Redacts = true");
                if (!decl.Blocks.IsEmpty)
                    trulicArgs.Add("Blocks = " + TagEmitter.Destinations(decl));
            }
            parts.Add($"[{target}: {EmittedTypeNames.TrulicTagAttribute}({string.Join(", ", trulicArgs)})]");

            // A tag that no module declares has no attribute class (TRULIC2047).
            if (module is not null && resolved is null)
                continue;
            var attrName = resolved is { } tag
                ? EmittedTypeNames.ForTag(tag.Declaration.Name)
                : CSharpSpelling.EscapeCSharpIdentifier(t.Name);
            if (resolved is { Module: var owner } && owner != module)
                attrName = $"global::{EmitNamespaceResolver.Resolve(owner, _session?.ProjectConfig)}.{attrName}";
            if (t.Arguments.Length == 0)
                parts.Add($"[{target}: {attrName}]");
            else
            {
                IEnumerable<Hir.BoundFieldInit> ordered = decl is not null
                    ? decl.Fields
                        .Select(field => t.Arguments.FirstOrDefault(a => a.Path.Length == 1 && a.Path[0] == field.Name))
                        .Where(a => a is not null)
                        .Cast<Hir.BoundFieldInit>()
                    : t.Arguments;
                var args = string.Join(", ", ordered.Select(a => TagArgument(scope, a.Value)));
                parts.Add($"[{target}: {attrName}({args})]");
            }
        }
        return string.Join(" ", parts) + " ";
    }

    /// <summary>A tag's argument, a constant of a <c>String</c>, <c>Integer</c> or <c>Boolean</c> field, written from the
    /// core IR of the module that applies the tag; outside one, only a literal is written.</summary>
    private static string TagArgument(Hir.BoundModule? module, Hir.BoundExpr value)
    {
        if (module is not null)
        {
            return Analysis.TagArguments.Constant(module, value) switch
            {
                string text => $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"",
                bool truth => truth ? "true" : "false",
                long number => ExpressionEmitSession.EmitIntegerLiteral(number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                _ => throw new InvalidOperationException($"the tag argument at {value.Location} is not an attribute constant"),
            };
        }
        return Hir.HirBinder.Unwrap(value) switch
        {
            Hir.BoundLiteral { Kind: LiteralKind.String } text => $"\"{CSharpSpelling.EscapeStringLiteral(text.Value)}\"",
            Hir.BoundLiteral { Kind: LiteralKind.Boolean } truth => truth.Value.ToLowerInvariant(),
            Hir.BoundLiteral { Kind: LiteralKind.Integer } number => number.Value,
            Hir.BoundUnary { Operator: "-", Operand: Hir.BoundLiteral { Kind: LiteralKind.Integer } negated } => "-" + negated.Value,
            _ => throw new InvalidOperationException(
                $"the tag argument at {value.Location} is written outside the core IR of the module that applies it"),
        };
    }
}
