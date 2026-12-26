using Spectre.Console;
using Trulic.Cli.Output;
using Trulic.Compiler.Docs;

namespace Trulic.Cli.Compare;

internal static class ComparisonOutput
{
    private const int MostRules = 10;

    public static void Write(IAnsiConsole console, DocsEvidence before, DocsEvidence after, DocsComparison comparison)
    {
        void Line(string text = "") => CliOutput.WriteUnwrapped(console, text);

        Line($"Old: {Shown(before.File)}, source {before.Source[..12]}, {Tool(before)}");
        Line($"New: {Shown(after.File)}, source {after.Source[..12]}, {Tool(after)}");
        foreach (var setting in Settings(before, after)) Line(setting);

        var pages = new Pages();
        foreach (var (group, title) in new[] { (ComparisonGroup.Lost, "Lost evidence"), (ComparisonGroup.Changed, "Changed behavior"), (ComparisonGroup.Unmatched, "Unmatched claims") })
        {
            var entries = comparison.Entries.Where(entry => entry.Group == group).ToList();
            if (entries.Count == 0) continue;
            Line();
            console.MarkupLine($"[{(group == ComparisonGroup.Changed ? "yellow" : "red")}]{title} ({entries.Count})[/]");
            foreach (var entry in entries)
            {
                Line();
                Line($"  {entry.Title}");
                foreach (var detail in entry.Details) Line($"    {detail}");
                if (entry.Before is { } old) Line($"    old: {pages.Link(before, old)}");
                if (entry.After is { } now) Line($"    new: {pages.Link(after, now)}");
            }
        }

        Line();
        if (comparison.Rewritten.Count != 0)
            Line($"Rules with another text: {string.Join(", ", comparison.Rewritten.Take(MostRules))}{(comparison.Rewritten.Count > MostRules ? $" and {comparison.Rewritten.Count - MostRules} more" : "")}");
        foreach (var note in comparison.Notes) Line($"Note: {note}");
        Line($"{comparison.Count(ComparisonGroup.Lost)} lost, {comparison.Count(ComparisonGroup.Changed)} changed, {comparison.Count(ComparisonGroup.Unmatched)} unmatched. "
            + $"{DocsComparison.Number(comparison.Kept, "claim")} kept {(comparison.Kept == 1 ? "its" : "their")} evidence, and {comparison.Added} {(comparison.Added == 1 ? "is" : "are")} new.");
    }

    private static string Tool(DocsEvidence evidence) => evidence.Toolchain switch
    {
        null => "an earlier version of Trulic",
        DocRevision.DevelopmentBuild => $"a {DocRevision.DevelopmentBuild} of Trulic",
        var release => $"Trulic {release}",
    };

    private static IEnumerable<string> Settings(DocsEvidence before, DocsEvidence after)
    {
        if (before.Settings is not { } old || after.Settings is not { } now) yield break;
        foreach (var name in old.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
        {
            var (was, value) = (old.GetValueOrDefault(name, "the default"), now.GetValueOrDefault(name, "the default"));
            if (was != value) yield return $"Setting {name}: {was} in the old build, {value} in the new one";
        }
    }

    private static string Shown(string file)
    {
        var relative = Path.GetRelativePath(CommandInput.StartDirectory, file);
        return relative.StartsWith("..", StringComparison.Ordinal) ? file : relative;
    }

    /// <summary>The pages beside the two files, each read once.</summary>
    private sealed class Pages
    {
        private readonly Dictionary<string, string?> _texts = new(StringComparer.Ordinal);

        public string Link(DocsEvidence evidence, DocsEvidence.Place place)
        {
            var source = place switch
            {
                { SourceFile: { } file, Line: { } line } => $"{file}:{line}",
                { Line: { } line } => $"line {line}",
                _ => place.SourceFile,
            };
            var page = Path.Combine(Path.GetDirectoryName(evidence.File)!, place.Module + ".md");
            if (!_texts.TryGetValue(page, out var text))
                _texts[page] = text = File.Exists(page) ? File.ReadAllText(page) : null;
            if (text is null) return source ?? place.Module;
            var anchor = new[] { place.Anchor, place.DeclarationAnchor }.FirstOrDefault(each => each.Length != 0 && text.Contains($"<a id=\"{each}\"></a>", StringComparison.Ordinal));
            return Shown(page) + (anchor is null ? "" : "#" + anchor) + (source is null ? "" : $"  {source}");
        }
    }
}
