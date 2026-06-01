using System.Text.Json;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Snapshot tests over the fixture corpus at <c>samples/refactors/</c>.
/// Each refactor has shared <c>sources/*.trulic</c>, a <c>cases.json</c>
/// describing operations, and per-case expected outputs under
/// <c>expected/&lt;case&gt;/</c>. Refusal cases assert the diagnostic code
/// instead of comparing files.
///
/// Regenerate snapshots with <c>TRULIC_UPDATE_SNAPSHOTS=1 dotnet test</c>
/// (review the diff before committing — the snapshots are the contract).
/// </summary>
public class RefactorFixtureTests
{
    private static readonly string CorpusRoot =
        Path.Combine(AppContext.BaseDirectory, "samples", "refactors");

    private static readonly string RepoCorpusRoot = FindRepoCorpusRoot();

    private static bool UpdateSnapshots =>
        Environment.GetEnvironmentVariable("TRULIC_UPDATE_SNAPSHOTS") == "1";

    public static TheoryData<string, string> AllCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var refactorDir in Directory.GetDirectories(CorpusRoot))
        {
            var casesFile = Path.Combine(refactorDir, "cases.json");
            if (!File.Exists(casesFile))
                continue;

            using var doc = JsonDocument.Parse(File.ReadAllText(casesFile));
            var refactor = doc.RootElement.GetProperty("refactor").GetString()!;
            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
                data.Add(refactor, c.GetProperty("name").GetString()!);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(AllCases))]
    public void Fixture_ProducesExpectedOutcome(string refactor, string caseName)
    {
        var refactorDir = Path.Combine(CorpusRoot, refactor);
        var @case = LoadCase(refactorDir, caseName);
        var sources = LoadSources(refactorDir);

        // Build the workspace from the corpus sources
        var workspace = new TrulicWorkspace();
        foreach (var (fileName, content) in sources)
            workspace.OpenDocument(ToUri(fileName), content);

        var (editsByFile, refusalCode, createdFile) = Run(refactor, workspace, @case);

        // Refusal cases: assert the exact diagnostic code, never any edits
        if (@case.TryGetProperty("expectRefusal", out var expected))
        {
            Assert.Equal(expected.GetString(), refusalCode);
            Assert.Empty(editsByFile);
            return;
        }

        Assert.Null(refusalCode);

        // Apply edits per file and compare against (or update) the snapshots
        var expectedDir = Path.Combine(RepoCorpusRoot, refactor, "expected", caseName);
        var actualByFile = new Dictionary<string, string>();

        foreach (var (fileName, edits) in editsByFile)
            actualByFile[fileName] = ExtractEngineTests.ApplyEdits(sources[fileName], edits);

        if (createdFile is not null)
            actualByFile[Path.GetFileName(createdFile.Uri)] = createdFile.Content;

        if (UpdateSnapshots)
        {
            if (Directory.Exists(expectedDir))
                Directory.Delete(expectedDir, recursive: true);
            Directory.CreateDirectory(expectedDir);
            foreach (var (fileName, content) in actualByFile)
                File.WriteAllText(Path.Combine(expectedDir, fileName), content);
            return;
        }

        Assert.True(Directory.Exists(expectedDir),
            $"No snapshot for {refactor}/{caseName}. Run with TRULIC_UPDATE_SNAPSHOTS=1 to create it.");

        var expectedFiles = Directory.GetFiles(expectedDir)
            .Select(f => Path.GetFileName(f)!)
            .OrderBy(f => f)
            .ToList();
        Assert.Equal(expectedFiles, actualByFile.Keys.OrderBy(f => f).ToList());

        foreach (var fileName in expectedFiles)
        {
            var expectedContent = File.ReadAllText(Path.Combine(expectedDir, fileName));
            Assert.Equal(NormalizeLineEndings(expectedContent), NormalizeLineEndings(actualByFile[fileName]));
        }
    }

    [Fact]
    public void Corpus_HasMinimumCoveragePerRefactor()
    {
        // The corpus must cover happy paths AND refusal paths for every refactor
        foreach (var refactorDir in Directory.GetDirectories(CorpusRoot))
        {
            var casesFile = Path.Combine(refactorDir, "cases.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(casesFile));
            var cases = doc.RootElement.GetProperty("cases").EnumerateArray().ToList();
            var refactor = Path.GetFileName(refactorDir);

            Assert.True(cases.Count >= 6, $"{refactor}: expected at least 6 cases, found {cases.Count}");
            Assert.Contains(cases, c => c.TryGetProperty("expectRefusal", out _));
            Assert.Contains(cases, c => !c.TryGetProperty("expectRefusal", out _));
        }
    }

    // -------------------------------------------------------------------------
    // Engine dispatch
    // -------------------------------------------------------------------------

    private static (Dictionary<string, IReadOnlyList<RangeEdit>> EditsByFile, string? RefusalCode, CreatedFile? NewFile)
        Run(string refactor, TrulicWorkspace workspace, JsonElement @case)
    {
        var uri = ToUri(@case.GetProperty("uri").GetString()!);
        var line = @case.GetProperty("line").GetInt32();
        var column = @case.GetProperty("column").GetInt32();

        switch (refactor)
        {
            case "rename":
            {
                var outcome = RenameEngine.Rename(
                    workspace, uri, line, column, @case.GetProperty("newName").GetString()!);
                return (GroupRenameEdits(outcome.Edits), outcome.Refusal?.Code, null);
            }

            case "move":
            {
                var newModuleUri = @case.TryGetProperty("newModuleUri", out var nm)
                    ? ToUri(nm.GetString()!)
                    : null;
                var outcome = MoveEngine.Move(
                    workspace, uri, line, column,
                    @case.GetProperty("targetModule").GetString()!, newModuleUri);
                return (GroupRangeEdits(outcome.Edits), outcome.Refusal?.Code, outcome.NewFile);
            }

            case "extract-type":
            {
                var outcome = ExtractEngine.ExtractType(
                    workspace, uri, line, column, @case.GetProperty("newName").GetString()!);
                return (GroupRangeEdits(outcome.Edits), outcome.Refusal?.Code, null);
            }

            case "extract-function":
            {
                var outcome = ExtractEngine.ExtractFunction(
                    workspace, uri, line, column,
                    @case.GetProperty("endLine").GetInt32(), @case.GetProperty("endColumn").GetInt32(),
                    @case.GetProperty("newName").GetString()!);
                return (GroupRangeEdits(outcome.Edits), outcome.Refusal?.Code, null);
            }

            default:
                throw new InvalidOperationException($"Unknown refactor kind '{refactor}'");
        }
    }

    private static Dictionary<string, IReadOnlyList<RangeEdit>> GroupRenameEdits(
        IReadOnlyList<RenameEdit>? edits)
    {
        if (edits is null)
            return new Dictionary<string, IReadOnlyList<RangeEdit>>();

        // Rename edits are single-line spans; lift them to range edits so one
        // applier handles every refactor
        return edits
            .GroupBy(e => Path.GetFileName(e.Uri))
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<RangeEdit>)g
                    .Select(e => new RangeEdit(e.Uri, e.Line, e.Column, e.Line, e.Column + e.Length, e.NewText))
                    .ToList());
    }

    private static Dictionary<string, IReadOnlyList<RangeEdit>> GroupRangeEdits(
        IReadOnlyList<RangeEdit>? edits)
    {
        if (edits is null)
            return new Dictionary<string, IReadOnlyList<RangeEdit>>();

        return edits
            .GroupBy(e => Path.GetFileName(e.Uri))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<RangeEdit>)g.ToList());
    }

    // -------------------------------------------------------------------------
    // Corpus loading
    // -------------------------------------------------------------------------

    private static JsonElement LoadCase(string refactorDir, string caseName)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(refactorDir, "cases.json")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (c.GetProperty("name").GetString() == caseName)
                return c.Clone();
        }
        throw new InvalidOperationException($"Case '{caseName}' not found");
    }

    private static Dictionary<string, string> LoadSources(string refactorDir)
    {
        var sources = new Dictionary<string, string>();
        foreach (var file in Directory.GetFiles(Path.Combine(refactorDir, "sources"), "*.trulic"))
            sources[Path.GetFileName(file)] = File.ReadAllText(file);
        return sources;
    }

    private static string ToUri(string fileName) => "file:///" + fileName;

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").TrimEnd('\n');

    /// <summary>
    /// The corpus directory in the repository (not the build output), so
    /// snapshot updates land in source control.
    /// </summary>
    private static string FindRepoCorpusRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "samples", "refactors");
            // The repo root also contains the solution's src directory; the build
            // output copy doesn't
            if (Directory.Exists(candidate) && Directory.Exists(Path.Combine(dir, "src")))
                return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        // Fall back to the build-output copy (snapshot update mode won't persist)
        return CorpusRoot;
    }
}
