using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// One declaration scheduled for live editor mutation measurement, with its
/// scope metadata and priority inputs.
/// </summary>
internal sealed record LiveMutationTarget(
    string TargetFqn,
    string ModuleName,
    bool InEditedFile,
    bool HasHostCode,
    string ScopeKey,
    IReadOnlySet<string> RunModuleNames,
    IReadOnlyList<string> BoundImplFiles);

/// <summary>
/// Pure planning helpers for scoped live editor mutation: compute per-target
/// scopes and bound host files once per workspace snapshot, and expand
/// invalidations when host C# files or host-referencing modules change.
/// </summary>
internal static class LiveMutationPlanner
{
    /// <summary>
    /// Plan scope metadata for every target in <paramref name="dirtyTargets"/>
    /// over the workspace's analyzed modules.
    /// </summary>
    public static IReadOnlyList<LiveMutationTarget> Plan(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        string? configDirectory,
        IReadOnlySet<string> dirtyTargets,
        string? editedModuleName)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(dirtyTargets);

        if (modules.Count == 0 || dirtyTargets.Count == 0)
            return [];

        var absolutePaths = modulePaths.Select(VerificationPipeline.ResolveSourcePath).ToList();
        var hostNames = MutationScope.HostNamesOf(modules, modulePaths);
        var scopeByModule = new Dictionary<int, MutationScope>();
        var moduleIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
            moduleIndexByName.TryAdd(modules[i].Name, i);

        var targets = new List<LiveMutationTarget>();
        foreach (var target in dirtyTargets.OrderBy(t => t, StringComparer.Ordinal))
        {
            var moduleName = ResolveModuleName(target, moduleIndexByName);
            if (moduleName is null || !moduleIndexByName.TryGetValue(moduleName, out var moduleIndex))
                continue;

            if (!scopeByModule.TryGetValue(moduleIndex, out var scope))
            {
                scope = MutationScope.Of(modules, modulePaths, absolutePaths, configDirectory, moduleIndex, hostNames);
                scopeByModule[moduleIndex] = scope;
            }

            var implFiles = BoundImplFilesOf(scope.Modules, scope.ModulePaths);
            var hasHostCode = scope.Modules.Any(m => m.ImplPaths.Count > 0);
            var inEditedFile = editedModuleName is not null
                && string.Equals(moduleName, editedModuleName, StringComparison.Ordinal);

            targets.Add(new LiveMutationTarget(
                target,
                moduleName,
                inEditedFile,
                hasHostCode,
                scope.Key,
                scope.RunNames,
                implFiles));
        }

        return targets;
    }

    /// <summary>
    /// Every declaration whose <see cref="MutationScope"/> binds any impl file
    /// in <paramref name="changedImplPaths"/>, or whose scope includes a host
    /// module in <paramref name="changedHostModules"/> (a host C# file can call
    /// a Trulic module without a Trulic import, so editing the host module's
    /// verify rows or impl file can change whether the callee's variants are
    /// distinguished).
    /// </summary>
    public static HashSet<string> AffectedByHostChanges(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        string? configDirectory,
        IReadOnlySet<string> changedImplPaths,
        IReadOnlySet<string>? changedHostModules = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(changedImplPaths);

        var affected = new HashSet<string>(StringComparer.Ordinal);
        if (modules.Count == 0 || (changedImplPaths.Count == 0 && (changedHostModules is null || changedHostModules.Count == 0)))
            return affected;

        var absolutePaths = modulePaths.Select(VerificationPipeline.ResolveSourcePath).ToList();
        var hostNames = MutationScope.HostNamesOf(modules, modulePaths);
        var normalizedChanged = changedImplPaths
            .Select(VerificationPipeline.ResolveSourcePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < modules.Count; i++)
        {
            var scope = MutationScope.Of(modules, modulePaths, absolutePaths, configDirectory, i, hostNames);
            var scopeTouchesHost =
                (changedHostModules is not null && scope.Modules.Any(m => changedHostModules.Contains(m.Name)))
                || BoundImplFilesOf(scope.Modules, scope.ModulePaths).Any(normalizedChanged.Contains);

            if (!scopeTouchesHost) continue;

            foreach (var decl in modules[i].Declarations)
            {
                if (LogicHasher.DeclName(decl) is { } name)
                    affected.Add(modules[i].Name + "." + name);
            }
        }

        return affected;
    }

    /// <summary>
    /// Every bound host impl file resolved from <paramref name="modules"/> and
    /// their aligned <paramref name="modulePaths"/>.
    /// </summary>
    public static IReadOnlyList<string> BoundImplFilesOf(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            if (modules[i].ImplPaths.Count == 0) continue;
            var baseDir = Path.GetDirectoryName(VerificationPipeline.ResolveSourcePath(modulePaths[i])) ?? ".";
            foreach (var rel in modules[i].ImplPaths)
            {
                if (Path.IsPathRooted(rel)) continue;
                files.Add(Path.GetFullPath(Path.Combine(baseDir, rel)));
            }
        }
        return files.OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    internal static string? ResolveModuleName(string targetFqn, IReadOnlyDictionary<string, int> moduleIndexByName) =>
        MutationScope.ResolveModuleName(targetFqn, moduleIndexByName.ContainsKey);
}
