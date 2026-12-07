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
