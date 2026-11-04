using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The workflow list and reader spellings are hand-kept; a new workflow or a reader through another helper needs a case.
/// These tests do not prove the full dependency graph.
/// </summary>
public class CiChangeSelectionTests
{
    [Theory]
    [InlineData("dotnet-tests.yml")]
    [InlineData("analyzer.yml")]
    [InlineData("extension.yml")]
    public void PushRuns_KeepTheirOwnConcurrencyGroup(string file)
    {
        var concurrency = WorkflowYaml.Child(WorkflowYaml.Root(".github/workflows/" + file), "concurrency");
        Assert.Equal("${{ github.workflow }}-${{ github.event_name == 'pull_request' && github.ref || github.run_id }}",
            WorkflowYaml.Scalar(concurrency, "group"));
        Assert.Equal("true", WorkflowYaml.Scalar(concurrency, "cancel-in-progress"));
    }

    [Fact]
    public void DocumentationSelection_CoversGrammarKeywordDrift()
    {
        var jobs = WorkflowYaml.Child(WorkflowYaml.Root(".github/workflows/dotnet-tests.yml"), "jobs");
        var steps = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(WorkflowYaml.Child(jobs, "e2e"), "steps"));
        var reference = Assert.Single(steps.Children, step => WorkflowYaml.Scalar(step, "name") == "Reference documentation checks");
        Assert.Contains("FullyQualifiedName~GrammarKeywordCoverageTests", WorkflowYaml.Scalar(reference, "run"));
    }

    [Fact]
    public void DocumentationSelection_CoversMarkdownAndTestingDocumentsReaders()
    {
        var jobs = WorkflowYaml.Child(WorkflowYaml.Root(".github/workflows/dotnet-tests.yml"), "jobs");
        var steps = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(WorkflowYaml.Child(jobs, "e2e"), "steps"));
        var docs = Assert.Single(steps.Children, step => WorkflowYaml.Scalar(step, "name") == "Documentation checks");
        var command = WorkflowYaml.Scalar(docs, "run")!;
        var terms = System.Text.RegularExpressions.Regex.Matches(command, @"FullyQualifiedName~([\w.]+)")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.NotEmpty(terms);
        var directory = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E");
        var readers = Directory.EnumerateFiles(directory, "*Tests.cs")
            .Where(path => Path.GetFileName(path) != nameof(CiChangeSelectionTests) + ".cs")
            .Where(path =>
            {
                var source = File.ReadAllText(path);
                return source.Contains("\"docs\"", StringComparison.Ordinal)
                    || source.Contains("\"docs/", StringComparison.Ordinal)
                    || source.Contains(".md\"", StringComparison.Ordinal)
                    || TestingDocuments.ReachedTypesIn(path).Overlaps([nameof(TestingDocuments), nameof(TypingCorpus)]);
            }).Select(Path.GetFileNameWithoutExtension).ToArray();
        Assert.NotEmpty(readers);
        foreach (var reader in readers)
        {
            Assert.True(reader!.StartsWith("Workflow", StringComparison.Ordinal)
                || terms.Any(term => ("Trulic.Compiler.Tests.E2E." + reader).Contains(term, StringComparison.Ordinal)),
                $"The documentation lane omits {reader}.");
        }
    }

    [Fact]
    public void DocumentationSelection_CoversTheCliProofChangelogReader()
    {
        var jobs = WorkflowYaml.Child(WorkflowYaml.Root(".github/workflows/dotnet-tests.yml"), "jobs");
        var steps = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(WorkflowYaml.Child(jobs, "e2e"), "steps"));
        var cli = Assert.Single(steps.Children, step =>
            WorkflowYaml.Scalar(step, "run")?.Contains("dotnet test src/Trulic.Cli.Tests/", StringComparison.Ordinal) == true);
        Assert.Equal("steps.changes.outputs.run != 'true' && steps.changes.outputs.docs == 'true'",
            WorkflowYaml.Scalar(cli, "if"));
        var command = WorkflowYaml.Scalar(cli, "run")!;
        Assert.Contains("--filter 'FullyQualifiedName~Trulic.Cli.Tests.ProofArtifactCommandTests.ProofCheckResultSchema_MatchesTheCompleteSerializedShape'", command);
        Assert.Contains("RunConfiguration.TreatNoTestsAsError=true", command);
    }

    [Theory]
    [InlineData("dotnet-tests.yml")]
    [InlineData("analyzer.yml")]
    [InlineData("extension.yml")]
    public void EveryWorkStep_UsesSelection(string file)
    {
        var jobs = Assert.IsType<YamlMappingNode>(WorkflowYaml.Child(
            WorkflowYaml.Root(".github/workflows/" + file), "jobs"));
        foreach (var (key, job) in jobs.Children)
        {
            if (((YamlScalarNode)key).Value == "workflow-gates") continue;
            var steps = Assert.IsType<YamlSequenceNode>(WorkflowYaml.Child(job, "steps")).Children;
            var selector = Assert.Single(steps, step => WorkflowYaml.Scalar(step, "id") == "changes");
            Assert.Equal("python .github/ci/select-changes.py", WorkflowYaml.Scalar(selector, "run"));
            Assert.Equal(file == "extension.yml" ? "extension" : "net",
                WorkflowYaml.Scalar(WorkflowYaml.Child(selector, "env"), "CI_LANE"));
            var checkout = Assert.Single(steps, step => WorkflowYaml.Scalar(step, "uses") == "actions/checkout@v4");
            Assert.Equal("0", WorkflowYaml.Scalar(WorkflowYaml.Child(checkout, "with"), "fetch-depth"));
            Assert.True(steps.IndexOf(checkout) < steps.IndexOf(selector));
            foreach (var step in steps)
            {
                if (step == checkout || step == selector) continue;
                if (WorkflowYaml.Scalar(step, "run") == "mkdir -p dumps") continue;
                var condition = WorkflowYaml.Scalar(step, "if");
                if (condition == "failure()" || WorkflowYaml.Scalar(step, "name") == "Every job this one waits on must have succeeded") continue;
                Assert.True(steps.IndexOf(selector) < steps.IndexOf(step));
                Assert.Contains("steps.changes.outputs.run", condition);
            }
        }
    }
}
