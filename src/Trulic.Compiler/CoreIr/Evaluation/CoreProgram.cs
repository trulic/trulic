using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>One module the evaluator runs: its lowered core IR, the analysis its types resolve through, its syntax,
/// the namespace its emitted C# takes, and the file its rows name.</summary>
internal sealed class CoreProgramModule
{
    public CoreProgramModule(CoreModule core, ModuleAnalysis analysis, string @namespace, string sourceFile)
    {
        Core = core;
        Analysis = analysis;
        Namespace = @namespace;
        SourceFile = sourceFile;
    }

    public CoreModule Core { get; }

    public ModuleAnalysis Analysis { get; }

    public ParsedModule Syntax => Core.Source.Syntax;

    public string Name => Core.Name;

    public string Namespace { get; }

    public string SourceFile { get; }

    /// <summary>The functions of this module that emit events, by name.</summary>
    public IReadOnlyDictionary<string, string> Emits { get; internal set; } = new Dictionary<string, string>();

    internal Dictionary<(SourceLocation Location, SourceLocation? End), CoreVerifyRow>? _verifyRows;

    internal Dictionary<(SourceLocation Location, SourceLocation? End), CoreVerifyRow> GetOrBuildVerifyRows(
        Func<CoreModule, Dictionary<(SourceLocation Location, SourceLocation? End), CoreVerifyRow>> build)
    {
        if (System.Threading.Volatile.Read(ref _verifyRows) is { } cached)
            return cached;
        var built = build(Core);
        return System.Threading.Interlocked.CompareExchange(ref _verifyRows, built, null) ?? built;
    }
}

/// <summary>A function of the program, with the facts a call of it needs.</summary>
internal sealed class CoreProgramFunction
{
    public CoreProgramFunction(CoreProgramModule module, CoreFunction core, Hir.BoundFunctionDecl declared)
    {
        Module = module;
        Core = core;
        Declared = declared;
        Target = $"{module.Name}.{core.Name}";
    }

    public CoreProgramModule Module { get; }

    public CoreFunction Core { get; }

    public Hir.BoundFunctionDecl Declared { get; }

    /// <summary>The name a call record and a branch table key it by: <c>Module.Function</c>.</summary>
    public string Target { get; }

    /// <summary>Whether the function returns a result: it declares a rejection.</summary>
    public bool Rejects { get; internal set; }

    /// <summary>Whether its error is a union of more than one channel's owner.</summary>
    public bool RejectsUnion { get; internal set; }

    /// <summary>The owners its channels name, in the order the union lists them, for a union error.</summary>
    public IReadOnlyList<string> UnionGroups { get; internal set; } = [];

    /// <summary>The name the emitted rejection union of the function has.</summary>
    public string UnionFullName { get; internal set; } = string.Empty;

    /// <summary>Whether it gathers the events it and its callees emit.</summary>
    public bool Emits { get; internal set; }

    /// <summary>Whether a row's call of it walks its parameters through their checks first.</summary>
    public bool EntryChecked { get; internal set; }

    /// <summary>The channels its clause rejects through, or null.</summary>
    public ChannelSet? Channels { get; internal set; }

    /// <summary>The number of locals a frame of it holds.</summary>
    public int FrameSize { get; internal set; }

    private sealed class CompiledSlot(CoreBranchSites sites, CoreCompiledFunction.Entry? entry)
    {
        public CoreBranchSites Sites { get; } = sites;
        public CoreCompiledFunction.Entry? Entry { get; } = entry;
    }

    private CompiledSlot? _compiled;
    private int _invokeCount;

    /// <summary>Compiles this function's pure primitive body after a small warmup threshold so one-off runs do not pay
    /// expression-tree compilation while high-volume fuzzing/exploration runs natively.</summary>
    internal CoreCompiledFunction.Entry? GetOrTryCompile(CoreBranchSites sites)
    {
        var slot = System.Threading.Volatile.Read(ref _compiled);
        if (slot is not null && ReferenceEquals(slot.Sites, sites))
            return slot.Entry;
        if (System.Threading.Interlocked.Increment(ref _invokeCount) < 256)
            return null;
        var entry = CoreCompiledFunction.TryCompile(this, sites);
        System.Threading.Volatile.Write(ref _compiled, new CompiledSlot(sites, entry));
        return entry;
    }
}

/// <summary>
/// The lowered core IR of every module a run reads, indexed for the evaluator: functions, aliases, records, unions,
/// errors and enums by their <c>Module.Name</c>, with the facts the emitted C# of each would carry (ADR-0049).
/// </summary>
internal sealed class CoreProgram
{
    private readonly Dictionary<string, CoreProgramModule> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CoreProgramFunction> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CoreProgramModule Module, CoreDecl Decl)> _declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CoreProgramModule Module, CoreConstant Decl)> _constants = new(StringComparer.Ordinal);

    private readonly CoreProgram? _parent;
    private readonly CoreProgramFunction? _overrideFunction;
    private readonly CoreProgramModule? _overrideModule;

    private readonly Dictionary<string, ParsedModule>? _unlowered;
    private readonly Func<ParsedModule, CoreProgramModule>? _lower;
    private readonly Action<CoreProgramModule>? _onModuleLowered;
    private HashSet<string>? _failedModules;
    private List<CoreProgramModule>? _modulesInOrder;

    private CoreProgram(CoreProgram parent, CoreProgramModule overrideModule, CoreProgramFunction overrideFunction)
    {
        _parent = parent;
        _overrideModule = overrideModule;
        _overrideFunction = overrideFunction;
        Syntax = parent.Syntax;
        EventUnions = parent.EventUnions;
    }

    private CoreProgram(CoreProgram parent, CoreProgramModule overrideModule, IReadOnlyList<ParsedModule> syntax)
    {
        _parent = parent;
        _overrideModule = overrideModule;
        Syntax = syntax;
        EventUnions = parent.EventUnions;
        Add(overrideModule);
    }

    private CoreProgram(
        IReadOnlyList<CoreProgramModule> modules,
        IReadOnlyList<ParsedModule> syntax,
        HashSet<string> eventUnions,
        IReadOnlyDictionary<string, List<Hir.BoundFunctionDecl>>? extrasByModule = null)
    {
        _modulesInOrder = [.. modules];
        Syntax = syntax;
        EventUnions = eventUnions;
        foreach (var module in modules)
            Add(module, extrasByModule is not null && extrasByModule.TryGetValue(module.Name, out var extras) ? extras : null);
    }

    private CoreProgram(
        IReadOnlyList<ParsedModule> syntax,
        Func<ParsedModule, CoreProgramModule> lower,
        HashSet<string>? eventUnions = null,
        Action<CoreProgramModule>? onModuleLowered = null)
    {
        Syntax = syntax;
        EventUnions = eventUnions ?? new HashSet<string>(StringComparer.Ordinal);
        _lower = lower;
        _onModuleLowered = onModuleLowered;
        _unlowered = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
        foreach (var module in syntax)
            if (!_unlowered.ContainsKey(module.Name))
                _unlowered[module.Name] = module;
    }

    private void Add(CoreProgramModule module, IReadOnlyList<Hir.BoundFunctionDecl>? extraFunctions = null)
    {
        _modules[module.Name] = module;
        var declaredFunctions = module.Core.Source.DeclarationsOf<Hir.BoundFunctionDecl>();
        if (extraFunctions is not null)
            declaredFunctions = declaredFunctions.Concat(extraFunctions);
        var functionsByName = declaredFunctions
            .GroupBy(function => function.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var declaration in module.Core.Declarations)
        {
            // A type, a function and a constant can share a name, so each kind has a table of its own. A name declared
            // twice in one kind is an error the analysis reports, and it reads the first declaration.
            var name = $"{module.Name}.{declaration.Name}";
            switch (declaration)
            {
                case CoreFunction function:
                    if (!_functions.ContainsKey(name) && functionsByName.TryGetValue(function.Name, out var syntaxDecl))
                        _functions[name] = Describe(module, function, syntaxDecl);
                    break;
                case CoreConstant constant:
                    if (!_constants.ContainsKey(name))
                        _constants[name] = (module, constant);
                    break;
                default:
                    if (!_declarations.ContainsKey(name))
                        _declarations[name] = (module, declaration);
                    break;
            }
        }
    }

    /// <summary>The modules lowered so far, without triggering lazy lowering of untouched modules.</summary>
    internal IEnumerable<CoreProgramModule> LoweredModules =>
        _parent is not null ? Modules : _modules.Values;

    /// <summary>Every module of the program; a program of declared types lowers each module it has not lowered yet.</summary>
    public IReadOnlyList<CoreProgramModule> Modules
    {
        get
        {
            if (_parent is not null)
            {
                if (_modulesInOrder is not null)
                    return _modulesInOrder;
                var parentModules = _parent.Modules;
                var list = new List<CoreProgramModule>(parentModules.Count);
                for (var i = 0; i < parentModules.Count; i++)
                {
                    var m = parentModules[i];
                    list.Add(_overrideModule is not null && string.Equals(m.Name, _overrideModule.Name, StringComparison.Ordinal)
                        ? _overrideModule
                        : m);
                }
                return _modulesInOrder = list;
            }
            if (_unlowered is not null)
                foreach (var name in _unlowered.Keys.ToList())
                    Lowered(name);
            return _modulesInOrder ??= [.. Syntax.Select(module => _modules.TryGetValue(module.Name, out var lowered) ? lowered : null).OfType<CoreProgramModule>().Distinct()];
        }
    }

    /// <summary>The syntax of every module, which emitted names and rejections resolve through.</summary>
    public IReadOnlyList<ParsedModule> Syntax { get; }

    /// <summary>The unions the project emits as domain events, as <c>Module.Name</c>.</summary>
    public HashSet<string> EventUnions { get; }

    /// <summary>Lowers <paramref name="written"/> into a program, with each decorating transitions block folded in as the
    /// emitter folds it. <paramref name="modulePaths"/> names the file each module's rows report, as the emitted manifest
    /// does. A module that <paramref name="typed"/> holds is bound over the typing that analysis already did; every other
    /// module is bound and typed as the emitter binds it.</summary>
    public static CoreProgram Build(
        IReadOnlyList<ParsedModule> written,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        ModuleAnalysisSet? typed = null)
    {
        if (written.Count != modulePaths.Count)
            throw new ArgumentException("Each module needs one path.", nameof(modulePaths));
        var modules = written;
        var lookup = ModuleVisibility.BuildModuleLookup(modules);
        var lowered = new List<CoreProgramModule>(modules.Count);
        foreach (var module in modules)
        {
            var bound = typed?.TryFor(module) is { } analysis
                ? Hir.HirBinder.BindOver(module, analysis)
                : Hir.HirBinder.Bind(module, modules);
            var core = CoreLowerer.Lower(bound);
            lowered.Add(new CoreProgramModule(core, bound.Analysis, EmitNamespaceResolver.Resolve(bound, config), modulePaths[lowered.Count])
            {
                Emits = IntentInferrer.InferEmits(module, modules, lookup),
            });
        }
        return new CoreProgram(lowered, modules, IntentInferrer.InferEventUnionNames(modules));
    }

    /// <summary>Lowers <paramref name="modules"/> into a program without re-binding them. Any
    /// <paramref name="extraFunctions"/> (such as synthesized transition-claim functions) are lowered and registered
    /// under their named module without mutating <see cref="ParsedModule.Declarations"/> or
    /// <see cref="Hir.BoundModule.Declarations"/>.</summary>
    public static CoreProgram Build(
        IReadOnlyList<Hir.BoundModule> modules,
        IReadOnlyList<(string ModuleName, Hir.BoundFunctionDecl Function)>? extraFunctions = null,
        IReadOnlyList<string>? modulePaths = null,
        TrulicProjectConfig? config = null)
    {
        if (modulePaths is not null && modules.Count != modulePaths.Count)
            throw new ArgumentException("Each module needs one path.", nameof(modulePaths));
        Dictionary<string, List<Hir.BoundFunctionDecl>>? extrasByModule = null;
        if (extraFunctions is { Count: > 0 })
        {
            var known = new HashSet<string>(modules.Select(module => module.Name), StringComparer.Ordinal);
            extrasByModule = new Dictionary<string, List<Hir.BoundFunctionDecl>>(StringComparer.Ordinal);
            foreach (var (moduleName, function) in extraFunctions)
            {
                if (!known.Contains(moduleName))
                    throw new ArgumentException($"Unknown module '{moduleName}'.", nameof(extraFunctions));
                if (!extrasByModule.TryGetValue(moduleName, out var list))
                    extrasByModule[moduleName] = list = [];
                list.Add(function);
            }
        }
        var written = modules.Select(module => module.Syntax).ToList();
        var lookup = ModuleVisibility.BuildModuleLookup(written);
        var lowered = new List<CoreProgramModule>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
        {
            var bound = modules[i];
            var extras = extrasByModule is not null && extrasByModule.TryGetValue(bound.Name, out var list) ? list : null;
            var core = CoreLowerer.Lower(bound, extras);
            var path = modulePaths is not null ? modulePaths[i] : bound.Name + ".trulic";
            lowered.Add(new CoreProgramModule(core, bound.Analysis, EmitNamespaceResolver.Resolve(bound, config), path)
            {
                Emits = IntentInferrer.InferEmits(bound.Syntax, written, lookup),
            });
        }
        return new CoreProgram(lowered, written, IntentInferrer.InferEventUnionNames(written), extrasByModule);
    }

    /// <summary>Builds a program over pre-bound <paramref name="modules"/> that lowers each module lazily on first
    /// access, avoiding Core-IR lowering for untouched modules in a focused check.</summary>
    public static CoreProgram BuildLazy(
        IReadOnlyList<Hir.BoundModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null,
        Action<CoreProgramModule>? onModuleLowered = null)
    {
        if (modules.Count != modulePaths.Count)
            throw new ArgumentException("Each module needs one path.", nameof(modulePaths));
        var written = new List<ParsedModule>(modules.Count);
        var boundByName = new Dictionary<string, (Hir.BoundModule Bound, string Path)>(modules.Count, StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            var bound = modules[i];
            written.Add(bound.Syntax);
            if (!boundByName.ContainsKey(bound.Name))
                boundByName[bound.Name] = (bound, modulePaths[i]);
        }
        var lookup = ModuleVisibility.BuildModuleLookup(written);
        var eventUnions = IntentInferrer.InferEventUnionNames(written);
        return new CoreProgram(
            written,
            syntax =>
            {
                var (bound, path) = boundByName[syntax.Name];
                var core = CoreLowerer.Lower(bound);
                return new CoreProgramModule(core, bound.Analysis, EmitNamespaceResolver.Resolve(bound, config), path)
                {
                    Emits = IntentInferrer.InferEmits(bound.Syntax, written, lookup),
                };
            },
            eventUnions,
            onModuleLowered);
    }

    /// <summary>A program of the declared types of <paramref name="modules"/>: no function has core IR, so a run that
    /// calls one refuses. Each module is lowered from the typed IR <paramref name="bind"/> gives when a run first reads
    /// it. The program is for one thread at a time.</summary>
    public static CoreProgram OfDeclaredTypes(IReadOnlyList<ParsedModule> modules, Func<ParsedModule, Hir.BoundModule> bind) =>
        new(modules, module =>
        {
            var bound = bind(module);
            return new CoreProgramModule(CoreLowerer.LowerTypes(bound), bound.Analysis, string.Empty, module.Name + ".trulic");
        });

    /// <summary>A lightweight overlay of this program where one function of <paramref name="moduleName"/> is replaced
    /// by <paramref name="newFunction"/> without re-lowering any other declaration or module.</summary>
    public CoreProgram WithReplacedFunction(
        string moduleName,
        Hir.BoundModule changedBoundModule,
        Hir.BoundFunctionDecl newDeclared,
        CoreFunction newFunction)
    {
        var baselineModule = Module(moduleName)
            ?? throw new ArgumentException($"Unknown module '{moduleName}'.", nameof(moduleName));
        var baselineFunction = Function(moduleName, newFunction.Name);
        if (baselineFunction is not null && newFunction.Verify.IsEmpty && !baselineFunction.Core.Verify.IsEmpty)
            newFunction = newFunction with { Verify = baselineFunction.Core.Verify };
        if (baselineFunction is not null && newFunction.Forall.IsEmpty && !baselineFunction.Core.Forall.IsEmpty)
            newFunction = newFunction with { Forall = baselineFunction.Core.Forall };
        var overlayModule = new CoreProgramModule(baselineModule.Core, changedBoundModule.Analysis, baselineModule.Namespace, baselineModule.SourceFile)
        {
            Emits = baselineModule.Emits,
            _verifyRows = baselineModule._verifyRows,
        };
        CoreProgramFunction described;
        if (baselineFunction is not null)
        {
            described = new CoreProgramFunction(overlayModule, newFunction, newDeclared)
            {
                Emits = baselineFunction.Emits,
                FrameSize = FrameSizeOf(newFunction.Locals),
                Rejects = baselineFunction.Rejects,
                Channels = baselineFunction.Channels,
                RejectsUnion = baselineFunction.RejectsUnion,
                UnionGroups = baselineFunction.UnionGroups,
                UnionFullName = baselineFunction.UnionFullName,
                EntryChecked = baselineFunction.EntryChecked,
            };
        }
        else
        {
            described = Describe(overlayModule, newFunction, newDeclared);
        }
        return new CoreProgram(this, overlayModule, described);
    }

    /// <summary>A lightweight overlay of this program where one module is re-lowered and all other modules stay shared,
    /// or null when the change starts or stops a function's events: a caller in another module is lowered by them.</summary>
    public CoreProgram? WithReplacedModule(
        string moduleName,
        Hir.BoundModule changedBoundModule,
        IReadOnlyList<ParsedModule> updatedSyntax)
    {
        var baselineModule = Module(moduleName)
            ?? throw new ArgumentException($"Unknown module '{moduleName}'.", nameof(moduleName));
        var emits = IntentInferrer.InferEmits(changedBoundModule.Syntax, updatedSyntax, ModuleVisibility.BuildModuleLookup(updatedSyntax));
        if (emits.Count != baselineModule.Emits.Count || emits.Keys.Any(name => !baselineModule.Emits.ContainsKey(name)))
            return null;
        var core = CoreLowerer.Lower(changedBoundModule);
        var overlayModule = new CoreProgramModule(core, changedBoundModule.Analysis, baselineModule.Namespace, baselineModule.SourceFile)
        {
            Emits = baselineModule.Emits,
        };
        return new CoreProgram(this, overlayModule, updatedSyntax);
    }

    private CoreProgramModule? Lowered(string name)
    {
        if (_overrideModule is not null && string.Equals(_overrideModule.Name, name, StringComparison.Ordinal))
            return _overrideModule;
        if (_parent is not null)
            return _parent.Lowered(name);
        if (_modules.TryGetValue(name, out var module))
            return module;
        if (_failedModules is not null && _failedModules.Contains(name))
            throw new CoreEvaluationRefusal($"lazy lowering of module '{name}' failed");
        if (_unlowered is null || !_unlowered.TryGetValue(name, out var syntax))
            return null;
        _unlowered.Remove(name);
        try
        {
            module = _lower!(syntax);
            _onModuleLowered?.Invoke(module);
        }
#pragma warning disable CA1031 // Any lowering or branch-indexing failure refuses evaluation so compiled fallback runs (ADR-0049).
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            (_failedModules ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
            throw new CoreEvaluationRefusal($"lazy lowering of module '{name}' failed: {ex.Message}");
        }
        Add(module);
        _modulesInOrder = null;
        return module;
    }

    public CoreProgramModule? Module(string name) => Lowered(name);

    public CoreProgramFunction? Function(string module, string name)
    {
        if (_overrideFunction is not null
            && string.Equals(_overrideFunction.Module.Name, module, StringComparison.Ordinal)
            && string.Equals(_overrideFunction.Core.Name, name, StringComparison.Ordinal))
            return _overrideFunction;
        if (_parent is not null)
        {
            if (_overrideFunction is null && _overrideModule is not null
                && string.Equals(_overrideModule.Name, module, StringComparison.Ordinal))
                return _functions.TryGetValue($"{module}.{name}", out var replaced) ? replaced : null;
            return _parent.Function(module, name);
        }
        return Lowered(module) is not null && _functions.TryGetValue($"{module}.{name}", out var function) ? function : null;
    }

    public IEnumerable<CoreProgramFunction> Functions
    {
        get
        {
            if (_parent is not null)
            {
                if (_overrideFunction is not null)
                {
                    foreach (var fn in _parent.Functions)
                        yield return string.Equals(fn.Target, _overrideFunction.Target, StringComparison.Ordinal)
                            ? _overrideFunction
                            : fn;
                    yield break;
                }
                foreach (var fn in _parent.Functions)
                    if (!string.Equals(fn.Module.Name, _overrideModule!.Name, StringComparison.Ordinal))
                        yield return fn;
                foreach (var fn in _functions.Values)
                    yield return fn;
                yield break;
            }
            _ = Modules;
            foreach (var fn in _functions.Values)
                yield return fn;
        }
    }

    /// <summary>The type declaration <paramref name="module"/> names <paramref name="name"/>; functions are under
    /// <see cref="Function"/>, constants under <see cref="Constant"/>.</summary>
    public (CoreProgramModule Module, CoreDecl Decl)? Declaration(string module, string name) =>
        Named(program => program._declarations, module, name);

    public (CoreProgramModule Module, CoreConstant Decl)? Constant(string module, string name) =>
        Named(program => program._constants, module, name);

    private T? Named<T>(Func<CoreProgram, Dictionary<string, T>> table, string module, string name) where T : struct
    {
        if (_parent is not null)
        {
            if (_overrideFunction is null && _overrideModule is not null
                && string.Equals(_overrideModule.Name, module, StringComparison.Ordinal))
                return table(this).TryGetValue($"{module}.{name}", out var replaced) ? replaced : null;
            return _parent.Named(table, module, name);
        }
        return Lowered(module) is not null && table(this).TryGetValue($"{module}.{name}", out var found) ? found : null;
    }

    public T? Declaration<T>(string module, string name) where T : CoreDecl =>
        Declaration(module, name)?.Decl as T;

    private CoreProgramFunction Describe(CoreProgramModule module, CoreFunction core, Hir.BoundFunctionDecl declared)
    {
        var function = new CoreProgramFunction(module, core, declared)
        {
            Emits = !declared.CommandEvents.IsEmpty || module.Emits.ContainsKey(core.Name),
            FrameSize = FrameSizeOf(core.Locals),
        };
        function.Rejects = declared.Synthesized ? declared.Rejects.Length > 0 : declared.EffectiveRejects is not null;
        if (function.Rejects)
        {
            var channels = declared.ChannelsIn(RejectionScope.For(module.Syntax, Syntax.Where(m => !ReferenceEquals(m, module.Syntax)).ToList()).Domains);
            if (channels is { HasProblem: false, Groups.Count: > 0 })
            {
                function.Channels = channels;
                if (channels.Groups.Count > 1)
                {
                    function.RejectsUnion = true;
                    function.UnionGroups = channels.Groups.Select(group => group.Name).ToList();
                    function.UnionFullName = $"{module.Namespace}.{EmittedTypeNames.FunctionsClass(module.Name)}+{core.Name}Rejection";
                }
            }
        }
        function.EntryChecked = declared.Parameters.Any(parameter =>
            parameter.Type.Type is { } type
            && CheckCarriers.Carries(type, module.Analysis, typeParametersCarry: false, new HashSet<string>(StringComparer.Ordinal)));
        return function;
    }

    internal static int FrameSizeOf(IEnumerable<CoreLocal> locals)
    {
        var size = 0;
        foreach (var local in locals)
            size = Math.Max(size, local.Id + 1);
        return size;
    }
}
