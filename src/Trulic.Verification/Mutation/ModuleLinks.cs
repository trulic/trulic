using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Mutation;

/// <summary>What joins the modules of one program: their imports, the modules their host code names, and the modules
/// whose errors their externs answer. It is read once for a program, and every module's scope is a walk over it.</summary>
internal sealed class ModuleLinks
{
    private readonly IReadOnlyList<ParsedModule> _modules;
    private readonly List<int>[] _imports;
    private readonly List<int>[] _dependents;
    private readonly Dictionary<string, List<int>> _injectors = new(StringComparer.Ordinal);

    private ModuleLinks(IReadOnlyList<ParsedModule> modules, IReadOnlyList<IReadOnlySet<int>>? hostNames)
    {
        _modules = modules;
        _imports = new List<int>[modules.Count];
        _dependents = new List<int>[modules.Count];
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            byName.TryAdd(modules[i].Name, i);
            _imports[i] = [];
            _dependents[i] = [];
        }

        ParsedModule? Named(string name) => byName.TryGetValue(name, out var index) ? modules[index] : null;
        for (var i = 0; i < modules.Count; i++)
        {
            foreach (var target in hostNames?[i] ?? (IEnumerable<int>)[])
                _dependents[target].Add(i);
            if (modules[i].SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var import in syntax.Imports)
                if (import.ModulePath is { } path && byName.TryGetValue(path, out var target))
                {
                    _imports[i].Add(target);
                    _dependents[target].Add(i);
                }
            var decls = syntax.Declarations;
            for (var d = 0; d < decls.Count; d++)
            {
                if (decls[d] is FunctionDeclarationSyntax function
                    && ExternContracts.InjectedError(modules[i], function, Named) is { } error)
                {
                    if (!_injectors.TryGetValue(error.Module, out var injectors))
                        _injectors[error.Module] = injectors = [];
                    injectors.Add(i);
                }
            }
        }
    }

    public static ModuleLinks Of(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<IReadOnlySet<int>>? hostNames = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return new ModuleLinks(modules, hostNames);
    }

    public IReadOnlyList<int> ScopeOf(int moduleIndex)
    {
        var dependents = new HashSet<int> { moduleIndex };
        var pending = new Stack<int>(dependents);
        while (pending.Count > 0)
            foreach (var dependent in _dependents[pending.Pop()])
                if (dependents.Add(dependent))
                    pending.Push(dependent);

        return WithImports(dependents);
    }

    internal IReadOnlyList<int> WithImports(IEnumerable<int> roots)
    {
        var scope = new HashSet<int>(roots);
        var pending = new Stack<int>(scope);
        while (pending.Count > 0)
        {
            var at = pending.Pop();
            foreach (var import in _imports[at])
                if (scope.Add(import))
                    pending.Push(import);
            if (_injectors.TryGetValue(_modules[at].Name, out var injectors))
                foreach (var injector in injectors)
                    if (scope.Add(injector))
                        pending.Push(injector);
        }
        return scope.Order().ToList();
    }
}
