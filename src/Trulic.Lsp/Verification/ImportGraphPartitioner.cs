using Trulic.Compiler.Ast;

namespace Trulic.Lsp.Verification;

internal static class ImportGraphPartitioner
{
    internal sealed record Component(IReadOnlyList<(string FilePath, ModuleDecl Module)> Members);

    internal static IReadOnlyList<Component> Partition(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);

        var byFile = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var (filePath, module) in modules)
            byFile[filePath] = module;

        var nameToFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (filePath, module) in byFile)
        {
            if (!nameToFiles.TryGetValue(module.Name, out var files))
                nameToFiles[module.Name] = files = new List<string>();
            files.Add(filePath);
        }

        var uf = new UnionFind(byFile.Keys);
        foreach (var (filePath, module) in byFile)
        {
            foreach (var other in nameToFiles[module.Name])
                uf.Union(filePath, other);

            foreach (var import in module.Imports)
            {
                if (nameToFiles.TryGetValue(import.ModulePath, out var targetFiles))
                    foreach (var target in targetFiles)
                        uf.Union(filePath, target);
            }
        }

        var byRoot = new Dictionary<string, List<(string FilePath, ModuleDecl Module)>>(StringComparer.Ordinal);
        foreach (var (filePath, module) in byFile)
        {
            var root = uf.Find(filePath);
            if (!byRoot.TryGetValue(root, out var members))
                byRoot[root] = members = new();
            members.Add((filePath, module));
        }

        return byRoot.Values
            .Select(members =>
            {
                var ordered = members.OrderBy(m => m.FilePath, StringComparer.Ordinal).ToList();
                return new Component(ordered);
            })
            .OrderBy(c => c.Members[0].FilePath, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Returns the connected component of <paramref name="seed"/> under the
    /// same-name and undirected-import relation, with <paramref name="seed"/>
    /// at index 0.
    /// </summary>
    internal static List<ModuleDecl> ComponentOf(
        IReadOnlyList<ModuleDecl> modules, ModuleDecl seed)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(seed);

        if (seed.Imports.Count == 0 && !AnyOtherReferences(modules, seed))
            return [seed];

        var byName = new Dictionary<string, List<ModuleDecl>>(StringComparer.Ordinal);
        var importersByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (!byName.TryGetValue(module.Name, out var list))
                byName[module.Name] = list = [];
            list.Add(module);
            foreach (var import in module.Imports)
            {
                if (!importersByName.TryGetValue(import.ModulePath, out var importers))
                    importersByName[import.ModulePath] = importers = [];
                importers.Add(module.Name);
            }
        }

        var visitedNames = new HashSet<string>(StringComparer.Ordinal) { seed.Name };
        var queue = new Queue<string>();
        queue.Enqueue(seed.Name);
        while (queue.Count > 0)
        {
            var name = queue.Dequeue();
            if (byName.TryGetValue(name, out var declared))
            {
                foreach (var module in declared)
                    foreach (var import in module.Imports)
                        if (visitedNames.Add(import.ModulePath))
                            queue.Enqueue(import.ModulePath);
            }
            if (importersByName.TryGetValue(name, out var importers))
            {
                foreach (var importer in importers)
                    if (visitedNames.Add(importer))
                        queue.Enqueue(importer);
            }
        }

        var result = new List<ModuleDecl> { seed };
        foreach (var module in modules)
        {
            if (!ReferenceEquals(module, seed) && visitedNames.Contains(module.Name))
                result.Add(module);
        }
        return result;
    }

    /// <summary>
    /// Returns every <c>(FilePath, Module)</c> in <paramref name="modules"/>
    /// reachable from <paramref name="seedFiles"/> under same-name and
    /// undirected-import edges.
    /// </summary>
    internal static List<(string FilePath, ModuleDecl Module)> ComponentOf(
        IReadOnlyDictionary<string, ModuleDecl> modules,
        IReadOnlyCollection<string> seedFiles)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(seedFiles);

        if (seedFiles.Count == 0)
            return [];

        if (seedFiles.Count == 1)
        {
            string onlyFile = null!;
            foreach (var f in seedFiles) onlyFile = f;
            if (modules.TryGetValue(onlyFile, out var onlyModule)
                && onlyModule.Imports.Count == 0
                && !AnyOtherReferences(modules, onlyFile, onlyModule.Name))
                return [(onlyFile, onlyModule)];
        }

        var byName = new Dictionary<string, List<ModuleDecl>>(StringComparer.Ordinal);
        var importersByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var module in modules.Values)
        {
            if (!byName.TryGetValue(module.Name, out var list))
                byName[module.Name] = list = [];
            list.Add(module);
            foreach (var import in module.Imports)
            {
                if (!importersByName.TryGetValue(import.ModulePath, out var importers))
                    importersByName[import.ModulePath] = importers = [];
                importers.Add(module.Name);
            }
        }

        var visitedNames = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var seedFile in seedFiles)
        {
            if (modules.TryGetValue(seedFile, out var seedModule) && visitedNames.Add(seedModule.Name))
                queue.Enqueue(seedModule.Name);
        }
        while (queue.Count > 0)
        {
            var name = queue.Dequeue();
            if (byName.TryGetValue(name, out var declared))
            {
                foreach (var module in declared)
                    foreach (var import in module.Imports)
                        if (visitedNames.Add(import.ModulePath))
                            queue.Enqueue(import.ModulePath);
            }
            if (importersByName.TryGetValue(name, out var importers))
            {
                foreach (var importer in importers)
                    if (visitedNames.Add(importer))
                        queue.Enqueue(importer);
            }
        }

        var result = new List<(string FilePath, ModuleDecl Module)>();
        foreach (var (filePath, module) in modules)
        {
            if (visitedNames.Contains(module.Name))
                result.Add((filePath, module));
        }
        return result;
    }

    private static bool AnyOtherReferences(IReadOnlyList<ModuleDecl> modules, ModuleDecl seed)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (ReferenceEquals(module, seed)) continue;
            if (string.Equals(module.Name, seed.Name, StringComparison.Ordinal))
                return true;
            for (var j = 0; j < module.Imports.Count; j++)
                if (string.Equals(module.Imports[j].ModulePath, seed.Name, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    private static bool AnyOtherReferences(
        IReadOnlyDictionary<string, ModuleDecl> modules, string seedFile, string seedName)
    {
        foreach (var (filePath, module) in modules)
        {
            if (string.Equals(filePath, seedFile, StringComparison.Ordinal)) continue;
            if (string.Equals(module.Name, seedName, StringComparison.Ordinal))
                return true;
            for (var j = 0; j < module.Imports.Count; j++)
                if (string.Equals(module.Imports[j].ModulePath, seedName, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    private sealed class UnionFind
    {
        private readonly Dictionary<string, string> _parent;

        public UnionFind(IEnumerable<string> items)
        {
            _parent = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items)
                _parent[item] = item;
        }

        public string Find(string x)
        {
            var root = x;
            while (!string.Equals(_parent[root], root, StringComparison.Ordinal))
                root = _parent[root];
            // Path compression.
            while (!string.Equals(_parent[x], root, StringComparison.Ordinal))
            {
                var next = _parent[x];
                _parent[x] = root;
                x = next;
            }
            return root;
        }

        public void Union(string a, string b)
        {
            if (!_parent.ContainsKey(a) || !_parent.ContainsKey(b)) return;
            var ra = Find(a);
            var rb = Find(b);
            if (string.Equals(ra, rb, StringComparison.Ordinal)) return;
            // Deterministic merge: smaller path becomes the root.
            if (string.CompareOrdinal(ra, rb) <= 0) _parent[rb] = ra;
            else _parent[ra] = rb;
        }
    }
}
