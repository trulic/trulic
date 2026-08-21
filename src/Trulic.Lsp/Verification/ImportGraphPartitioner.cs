using Trulic.Compiler.Ast;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Partitions a workspace's modules into the connected components of its
/// <em>undirected</em> import graph (ADR-0004 §multi-driver). Two modules
/// share a component when one imports the other (directly or transitively);
/// modules in different components never reference each other, so they can be
/// compiled and verified by independent <see cref="Trulic.Verification.IncrementalDriver"/>s — the
/// soundness condition for the per-import-closure driver split.
///
/// <para>The graph is keyed by module <see cref="ModuleDecl.Name"/>, the same
/// key the compiler resolves <see cref="ImportDecl.ModulePath"/> against
/// (<c>SemanticAnalyzer</c>'s symbol tables and <c>CSharpEmitter</c>'s module
/// lookup are both name-keyed). An import to an unknown module contributes no
/// edge — that module simply isn't in the workspace.</para>
///
/// <para>Pure and deterministic: components are returned ordered by their
/// minimum file path so the assignment is stable across edits that don't
/// change topology, which lets <see cref="DriverPool"/> reuse warm drivers.</para>
/// </summary>
internal static class ImportGraphPartitioner
{
    /// <summary>One partition: the (filePath, module) members of a component.</summary>
    internal sealed record Component(IReadOnlyList<(string FilePath, ModuleDecl Module)> Members);

    /// <summary>
    /// Group <paramref name="modules"/> into import-closure components. A file
    /// path appearing more than once keeps its last occurrence (mirrors the
    /// driver's own last-write-wins on <see cref="Trulic.Verification.IncrementalDriver.ApplyEdit"/>).
    /// </summary>
    internal static IReadOnlyList<Component> Partition(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);

        // De-dupe by file path (last wins) and index by module name. Two files
        // can in principle declare the same module name; the name index keeps
        // the first so the graph stays well-defined, and both files still land
        // in the same component because they share that name node.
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

        // Union-find over file paths. Union a file with every file that
        // declares a module it imports (undirected), and with every other file
        // sharing its own module name.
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

        // Gather members per root, then order members by path and components by
        // their min path for a stable, edit-insensitive assignment.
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
