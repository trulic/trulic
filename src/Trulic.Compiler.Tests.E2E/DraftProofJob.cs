using System.Reflection;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The job in <c>dotnet-tests.yml</c> that a draft pull request still runs, and
/// what it selects.
/// </summary>
/// <remarks>
/// Which jobs those are is DERIVED from the workflow — a job runs unless its
/// <c>if</c> excludes drafts or excludes pull requests altogether — and a guard
/// this reader does not recognise is refused by name rather than assumed
/// harmless, so a new way of skipping a job cannot quietly empty the set. The
/// filter is then read from a step INSIDE one of those jobs, not from the first
/// one in the file.
/// <para>
/// The reading lives here rather than in one gate because several classes ask
/// it about themselves: every class the required check must run holds its own
/// membership through <see cref="AssertSelects"/>, and
/// <see cref="WorkflowDraftGateTests"/> holds the anchoring property over
/// all of them.
/// </para>
/// </remarks>
internal static class DraftProofJob
{
    public const string WorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>
    /// One <c>FullyQualifiedName~&lt;term&gt;</c> filter term.
    /// </summary>
    /// <remarks>
    /// The dot is in the character class, and it is load-bearing: the committed
    /// term is namespace-qualified, and a reader stopping at the first dot would
    /// read the anchor as the bare word it anchors — reporting that a class
    /// enters by a name the workflow does not actually filter on.
    /// </remarks>
    private static readonly Regex FilterTerm = new(
        @"FullyQualifiedName~(?<term>[A-Za-z0-9_.]+)", RegexOptions.Compiled);

    /// <summary>The test project a <c>dotnet test</c> command names.</summary>
    private static readonly Regex TestedProject = new(
        @"dotnet test\s+(?<project>\S+\.csproj)", RegexOptions.Compiled);

    /// <summary>Every job the test workflow declares.</summary>
    public static IEnumerable<KeyValuePair<YamlNode, YamlNode>> Jobs()
    {
        var jobs = (YamlMappingNode)WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs")!;

        Assert.NotEmpty(jobs.Children);
        return jobs.Children;
    }

    /// <summary>The jobs a draft pull request still runs.</summary>
    public static IEnumerable<KeyValuePair<YamlNode, YamlNode>> RunningOnADraft() =>
        Jobs().Where(job =>
        {
            var guard = WorkflowYaml.Scalar(job.Value, "if");
            return guard is null || (!SkipsDrafts(guard) && !SkipsPullRequests(guard));
        });

    public static bool SkipsDrafts(string guard) =>
        guard.Contains("draft", StringComparison.OrdinalIgnoreCase);

    public static bool SkipsPullRequests(string guard) =>
        guard.Contains("github.event_name", StringComparison.Ordinal)
        && guard.Contains("pull_request", StringComparison.Ordinal);

    /// <summary>
    /// The <c>FullyQualifiedName~</c> terms those jobs' own steps filter on.
    /// Read from inside the job, because the first filter in the FILE belongs
    /// to whichever job happens to be written first.
    /// </summary>
    public static List<string> Terms() =>
        [.. RunScripts()
            .SelectMany(run => FilterTerm.Matches(run).Select(match => match.Groups["term"].Value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(term => term, StringComparer.Ordinal)];

    /// <summary>The test projects those jobs' own steps run.</summary>
    public static List<string> TestedProjects() =>
        [.. RunScripts()
            .SelectMany(run => TestedProject.Matches(run).Select(match => match.Groups["project"].Value))
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The membership pin one gate class takes out on itself, and it asks BOTH
    /// halves of "selected by".
    ///
    /// <para>The filter, read from the committed workflow — against the class's
    /// name ALONE, because a term matching only past the class's dot selects one
    /// method and leaves its siblings behind. And the ASSEMBLY the job runs the
    /// filter against: a job repointed at another project matches the same term
    /// and runs none of these tests.</para>
    /// </summary>
    public static void AssertSelects(Type gate)
    {
        var terms = Terms();

        Assert.True(
            terms.Count > 0,
            "No job in " + WorkflowPath + " both runs on a draft pull request and selects tests by "
            + "name. Whatever '" + gate.Name + "' is called, its decision is then held only by jobs a "
            + "draft skips.");

        var project = Path.GetFileNameWithoutExtension(gate.Assembly.Location);

        Assert.Contains(
            TestedProjects(),
            tested => tested.Contains(project, StringComparison.Ordinal));

        Assert.True(
            terms.Any(term => ClassNameView(gate).Contains(term, StringComparison.Ordinal)),
            $"The class '{gate.Name}' is not selected by its CLASS name. The jobs a draft pull request "
            + "runs filter on: " + string.Join(", ", terms) + ". The decision this class holds would "
            + "then be held only by jobs a draft skips. Rename the class back into the convention, or "
            + "move the decision to a job that runs.");
    }

    /// <summary>
    /// Every test in the assembly the filter selects WITHOUT its class being
    /// selected — that is, by its own method name.
    ///
    /// <para>Both sides come from different owners: the terms from the committed
    /// workflow, the members from the assembly. A test here is a claim that
    /// enters the required check alone and leaves it alone, in silence, the day
    /// somebody renames the method.</para>
    /// </summary>
    public static List<string> EntrantsByMethodName(Assembly assembly, out int inspected)
    {
        var terms = Terms();
        var entrants = new List<string>();
        var count = 0;

        foreach (var type in assembly.GetTypes())
        {
            var byClassName = ClassNameView(type);
            var selected = terms.Any(term => byClassName.Contains(term, StringComparison.Ordinal));

            foreach (var method in TestMethods(type))
            {
                count++;

                if (selected)
                {
                    continue;
                }

                var fullyQualified = byClassName + method.Name;
                if (terms.Any(term => fullyQualified.Contains(term, StringComparison.Ordinal)))
                {
                    entrants.Add(fullyQualified);
                }
            }
        }

        inspected = count;
        return entrants;
    }

    /// <summary>
    /// As much of a fully-qualified name as the filter can read without a
    /// method: the namespace, the class, and the dot that separates them from
    /// one. A term found here selects every method the class has; a term found
    /// only past that dot selects one.
    /// </summary>
    private static string ClassNameView(Type type) => type.FullName + ".";

    /// <summary>
    /// A type's test methods, asked of the attribute xUnit itself dispatches on
    /// rather than of a list of attribute names — <c>[Theory]</c> and any
    /// derived fact are the same question.
    /// </summary>
    private static IEnumerable<MethodInfo> TestMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes(inherit: true).OfType<FactAttribute>().Any());

    private static IEnumerable<string> RunScripts() =>
        RunningOnADraft()
            .SelectMany(job => Steps(job.Value))
            .Select(step => WorkflowYaml.Scalar(step, "run"))
            .Where(run => run is not null)!;

    private static IEnumerable<YamlNode> Steps(YamlNode job) =>
        WorkflowYaml.Child(job, "steps") is YamlSequenceNode sequence ? sequence.Children : [];
}
