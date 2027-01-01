using Trulic.Cli.Inspection;
using Trulic.Compiler.Config;
using Trulic.Verification;

namespace Trulic.Cli.Compare;

internal sealed record ComparisonSource(string Source, string[] Decisions);

internal sealed record ComparisonProject(TrulicRoot Root, SourceMap Map, List<VerifyRun> Runs)
{
    internal string Digest => Map.Docs.Revision!.SourceDigest;

    internal static ComparisonProject Read(string side, string directory, CancellationToken token)
    {
        var path = Path.Combine(Path.GetFullPath(directory, CommandInput.StartDirectory), TrulicProjectConfigLoader.FileName);
        if (!File.Exists(path)) throw new InvalidDataException($"No trulic.json in the {side} directory.");
        var root = TrulicRoot.Open(path);
        var runs = new List<VerifyRun>();
        var map = SourceMap.Read(root, true, token, runs);
        return new(root, map, runs);
    }

    internal RevisionRule Function(string side, string name)
    {
        var selected = Map.Select(name).Target;
        if (selected.Kind != "function") throw new InvalidDataException("Choose a pure function.");
        var run = Runs.Single(r => r.ModuleFiles.ContainsKey(selected.Module));
        return new(side, run, selected.Module, null, selected.Key, new Dictionary<Trulic.Compiler.Docs.DocDecisionLocation, string[]>());
    }

    internal ComparisonSource Describe(RevisionRule rule)
    {
        var item = Map.Select(rule.Name);
        var current = new CurrentRule(item, Map.Docs.Modules.Single(m => m.Name == item.Target.Module), Map.Declarations);
        return new(Digest, [.. Map.Docs.Decisions.Where(d => !d.Restricted && d.Id is not null
            && d.Targets.Any(t => current.Matches(item.Target, t))).Select(d => d.Id!).Order(StringComparer.Ordinal)]);
    }

    internal void RequireIndependentOf(ComparisonProject baseline, ComparisonProject candidate)
    {
        var revisions = baseline.Runs.Concat(candidate.Runs).SelectMany(r => r.Sources.Values)
            .ToLookup(source => source.Text, StringComparer.Ordinal);
        foreach (var source in Runs.SelectMany(r => r.Sources.Values))
        foreach (var other in revisions[source.Text])
            if (ProjectFolders.SamePath(source.Path!, other.Path!) ||
                SourceFileIdentity.Read(source.Path!) == SourceFileIdentity.Read(other.Path!))
                throw new InvalidDataException("Use a separate policy project that shares no source files with either revision.");
    }
}
