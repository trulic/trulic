using System.Reflection;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Which jobs a draft pull request still runs, and what each of them selects.
/// </summary>
/// <remarks>
/// <b>Three readings, one rule: refuse what has not been proven read.</b> A job
/// runs on a draft unless something stops it, and there are three ways to be
/// wrong about that — the guard, the dependencies, and the test filter the job's
/// own step passes. Each is read by a reader that recognises a bounded set of
/// shapes and FAILS BY NAME on anything else, rather than reading it partially
/// or assuming it harmless. The alternative is an enumerator, and extending an
/// enumerator is not a fix for an enumerator: each new arm silently withdraws a
/// refusal the previous one made. #871 settled this shape for workflow keys.
/// <para>
/// <b>The guard</b> is split on <c>&amp;&amp;</c> and each conjunct classified
/// for what it does to two questions — does the job run on a DRAFT pull request,
/// and does it run on a READY one. A conjunct outside the vocabulary refuses the
/// whole guard. Polarity is part of the classification rather than a keyword
/// search, so <c>draft == true</c> is read as running on drafts, which is what
/// it does.
/// </para>
/// <para>
/// <b>The dependencies.</b> GitHub skips a job whose <c>needs</c> were skipped,
/// unless its condition causes it to continue, so a one-line <c>needs:</c> is a
/// second way to take a job off a draft head with no <c>if:</c> to inspect. The
/// closure is resolved here; a <c>needs</c> naming a job the file does not
/// declare, or a cycle, refuses.
/// </para>
/// <para>
/// <b>The filter.</b> Only one shape is evaluated: a whole <c>--filter</c> value
/// that is a single <c>FullyQualifiedName~</c> clause. VSTest's grammar also has
/// <c>!~</c>, <c>&amp;</c>, <c>|</c> and other properties, and a reader that
/// scrapes inclusion clauses out of an expression it does not evaluate reports
/// on a filter that is not the committed one — an exclusion clause beside the
/// anchor removes the whole gate from the job with nothing red.
/// </para>
/// <para>
/// The population is every workflow that triggers on <c>pull_request</c>, not
/// one file, because "the one job a draft still runs" is a claim over
/// <c>.github/workflows/</c>.
/// </para>
/// </remarks>
internal static class DraftProofJob
{
    public const string WorkflowFolder = ".github/workflows";

    /// <summary>The workflow whose own triggers this repository reasons about by name.</summary>
    public const string TestWorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>
    /// One <c>dotnet test</c> command in a job a draft pull request runs: the
    /// project it names, and the filter it passes. <c>Term</c> is null when the
    /// command passes no filter, which selects every test the project has.
    /// </summary>
    /// <remarks>
    /// Project and term travel TOGETHER because "selected by" is one question.
    /// Read separately, a job repointed at another project still answers yes to
    /// a term matched somewhere else in the file.
    /// </remarks>
    public sealed record Selection(string Workflow, string Job, string Project, string? Term);

    /// <summary>The whole value of a <c>--filter</c> argument this reader evaluates.</summary>
    private static readonly Regex UnderstoodFilter = new(
        @"^FullyQualifiedName~[A-Za-z0-9_.]+$", RegexOptions.Compiled);

    private static readonly Regex ShellWord = new(
        @"""[^""]*""|'[^']*'|\S+", RegexOptions.Compiled);

    private static readonly Regex EventNameTest = new(
        @"^github\.event_name (?<op>==|!=) '(?<event>[A-Za-z_]+)'$", RegexOptions.Compiled);

    private static readonly Regex DraftTest = new(
        @"^github\.event\.pull_request\.draft (?<op>==|!=) (?<value>true|false)$", RegexOptions.Compiled);

    /// <summary>What one conjunct of a guard says about the two heads that matter.</summary>
    private readonly record struct Clause(bool OnDraft, bool OnReady, bool ContinuesPastSkippedNeeds);

    private readonly record struct JobFacts(bool OnDraft, bool OnReady, bool ContinuesPastSkippedNeeds, List<string> Needs);

    /// <summary>
    /// Every shape any of the three readers met and could not classify, named.
    /// </summary>
    public static List<string> Refusals()
    {
        var refusals = new List<string>();
        _ = Read(refusals);
        return refusals;
    }

    /// <summary>Every <c>dotnet test</c> command a draft pull request still reaches.</summary>
    public static List<Selection> Selections()
    {
        var refusals = new List<string>();
        var selections = Read(refusals);

        Assert.True(
            refusals.Count == 0,
            "The draft-proof set rests on shapes this reader cannot classify, so it is a guess:\n"
            + string.Join('\n', refusals)
            + "\nTeach the reader the shape, or the set below is not derived.");

        return selections;
    }

    /// <summary>
    /// The membership pin one gate class takes out on itself, asking both halves
    /// of "selected by" AT ONCE: a single <c>dotnet test</c> command that both
    /// runs this class's assembly and selects it by its CLASS name alone.
    /// </summary>
    /// <remarks>
    /// The assembly is compared by identity, not containment: a job repointed at
    /// <c>Trulic.Compiler.Tests.E2E.Other</c> contains this assembly's name and
    /// runs none of these tests.
    /// </remarks>
    public static void AssertSelects(Type gate)
    {
        var selections = Selections();
        var assembly = gate.Assembly.GetName().Name!;

        Assert.True(
            selections.Count > 0,
            "No job that a draft pull request runs invokes `dotnet test` at all, so whatever '"
            + gate.Name + "' is called, the decision it holds runs only in jobs a draft skips.");

        var forThisAssembly = selections
            .Where(selection => ProjectName(selection.Project).Equals(assembly, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            forThisAssembly.Count > 0,
            "No job a draft pull request runs tests '" + assembly + "'. Those jobs run: "
            + string.Join(", ", selections.Select(selection => ProjectName(selection.Project)))
            + ". A job repointed at another project matches the same filter and runs none of these tests.");

        Assert.True(
            forThisAssembly.Any(selection => Matches(selection, ClassNameView(gate))),
            $"The class '{gate.Name}' is not selected by its CLASS name. The commands a draft pull "
            + "request reaches filter on: "
            + string.Join(", ", forThisAssembly.Select(selection => selection.Term ?? "(no filter)"))
            + ". The decision this class holds would then run only in jobs a draft skips. Rename the "
            + "class back into the convention, or move the decision to a job that runs.");
    }

    /// <summary>
    /// Every test in the assembly a draft-proof command selects WITHOUT its class
    /// being selected — that is, by its own method name.
    /// </summary>
    /// <remarks>
    /// The two sides come from different owners: the filter from the committed
    /// workflow, the members from the assembly and from the attribute xUnit
    /// itself dispatches on.
    /// </remarks>
    public static List<string> EntrantsByMethodName(Assembly assembly, out int inspected)
    {
        var selections = For(assembly);
        var entrants = new List<string>();
        var count = 0;

        foreach (var type in assembly.GetTypes())
        {
            var byClassName = ClassNameView(type);
            var selected = selections.Any(selection => Matches(selection, byClassName));

            foreach (var method in TestMethods(type))
            {
                count++;

                if (!selected && selections.Any(selection => Matches(selection, byClassName + method.Name)))
                {
                    entrants.Add(byClassName + method.Name);
                }
            }
        }

        inspected = count;
        return entrants;
    }

    /// <summary>Every test class in the assembly a draft-proof command selects whole.</summary>
    public static List<Type> SelectedTypes(Assembly assembly)
    {
        var selections = For(assembly);

        return [.. assembly.GetTypes()
            .Where(type => TestMethods(type).Any())
            .Where(type => selections.Any(selection => Matches(selection, ClassNameView(type))))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)];
    }

    /// <summary>Every job a draft pull request runs, as <c>workflow: job</c>.</summary>
    public static List<string> JobsRunningOnADraft()
    {
        var refusals = new List<string>();
        var named = new List<string>();

        foreach (var (path, jobs) in PullRequestWorkflows(refusals))
        {
            foreach (var name in jobs.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (RunsOnADraft(name, jobs, refusals, []))
                {
                    named.Add(Path.GetFileName(path) + ": " + name);
                }
            }
        }

        return named;
    }

    /// <summary>Jobs that run on a draft pull request but NOT on a ready one.</summary>
    /// <remarks>
    /// Such a job never reports a real result on the head a merge reads, so it
    /// cannot stand in for a ready run — it inverts the mitigation the rest of
    /// this file rests on. None exists; this names one if it arrives.
    /// </remarks>
    public static List<string> JobsSkippingReadyPullRequests()
    {
        var refusals = new List<string>();
        var named = new List<string>();

        foreach (var (path, jobs) in PullRequestWorkflows(refusals))
        {
            foreach (var name in jobs.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (jobs[name].OnDraft && !jobs[name].OnReady)
                {
                    named.Add(Path.GetFileName(path) + ": " + name);
                }
            }
        }

        return named;
    }

    /// <summary>
    /// As much of a fully-qualified name as a filter can read without a method:
    /// the namespace, the class, and the dot that separates them from one.
    /// </summary>
    /// <remarks>
    /// A term found here selects every method the class has, so membership is the
    /// class's and entire. The term is a SUBSTRING, not a class-name match: a
    /// nested namespace whose text carries the term selects its classes too,
    /// whatever they are called. That direction only adds, and
    /// <see cref="WorkflowDraftGateTests.EverySelectedClass_PinsItsOwnMembership"/>
    /// names what arrives that way rather than blessing it.
    /// </remarks>
    public static string ClassNameView(Type type) => type.FullName + ".";

    /// <summary>
    /// A type's test methods, asked of the attribute xUnit itself dispatches on
    /// rather than of a list of attribute names — <c>[Theory]</c> and any derived
    /// fact are the same question.
    /// </summary>
    public static IEnumerable<MethodInfo> TestMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes(inherit: true).OfType<FactAttribute>().Any());

    private static List<Selection> For(Assembly assembly) =>
        [.. Selections().Where(selection =>
            ProjectName(selection.Project).Equals(assembly.GetName().Name, StringComparison.Ordinal))];

    /// <summary>What the committed filter does to one fully-qualified name.</summary>
    private static bool Matches(Selection selection, string fullyQualified) =>
        selection.Term is null || fullyQualified.Contains(selection.Term, StringComparison.Ordinal);

    private static string ProjectName(string project) =>
        Path.GetFileNameWithoutExtension(project.Replace('\\', '/'));

    // ---- the readers --------------------------------------------------------

    private static List<Selection> Read(List<string> refusals)
    {
        var selections = new List<Selection>();

        foreach (var (path, jobs) in PullRequestWorkflows(refusals))
        {
            var declared = (YamlMappingNode)WorkflowYaml.Child(WorkflowYaml.Root(path), "jobs")!;

            foreach (var name in jobs.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (!RunsOnADraft(name, jobs, refusals, []))
                {
                    continue;
                }

                foreach (var command in TestCommands(declared.Children[new YamlScalarNode(name)]))
                {
                    selections.Add(ReadFilter(Path.GetFileName(path), name, command, refusals));
                }
            }
        }

        return selections;
    }

    /// <summary>
    /// Every workflow a pull request can trigger, with its jobs classified. A
    /// workflow whose <c>types</c> list omits the event that fires on a pushed
    /// head is refused rather than assumed either way.
    /// </summary>
    private static IEnumerable<(string Path, Dictionary<string, JobFacts> Jobs)> PullRequestWorkflows(List<string> refusals)
    {
        foreach (var file in Directory
            .EnumerateFiles(TestingDocuments.PathOf(WorkflowFolder), "*.yml")
            .OrderBy(file => file, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            var relative = WorkflowFolder + "/" + name;
            var document = WorkflowYaml.Root(relative);

            if (WorkflowYaml.Child(WorkflowYaml.Child(document, "on"), "pull_request") is not { } trigger)
            {
                continue;
            }

            if (WorkflowYaml.Child(trigger, "types") is YamlSequenceNode types
                && !Sequence(types).Contains("synchronize", StringComparer.Ordinal))
            {
                refusals.Add(
                    $"  {name}: on.pull_request.types omits 'synchronize', so whether its jobs reach a "
                    + "pushed draft head is not something this reader can say.");
                continue;
            }

            if (WorkflowYaml.Child(document, "jobs") is not YamlMappingNode declared)
            {
                refusals.Add($"  {name}: declares no jobs mapping.");
                continue;
            }

            var jobs = new Dictionary<string, JobFacts>(StringComparer.Ordinal);

            foreach (var entry in declared.Children)
            {
                var job = ((YamlScalarNode)entry.Key).Value!;
                var clause = Classify(WorkflowYaml.Scalar(entry.Value, "if"), name, job, refusals);
                jobs[job] = new JobFacts(
                    clause.OnDraft, clause.OnReady, clause.ContinuesPastSkippedNeeds, Needs(entry.Value));
            }

            yield return (relative, jobs);
        }
    }

    /// <summary>
    /// One guard, as its conjuncts. An unwrapped expression and a
    /// <c>${{ … }}</c> one are the same guard; a conjunct outside the vocabulary
    /// refuses the whole job rather than being dropped from the conjunction,
    /// which would read as permission.
    /// </summary>
    private static Clause Classify(string? guard, string workflow, string job, List<string> refusals)
    {
        var permissive = new Clause(OnDraft: true, OnReady: true, ContinuesPastSkippedNeeds: false);

        if (guard is null)
        {
            return permissive;
        }

        var expression = Regex.Replace(guard.Trim(), @"^\$\{\{(.*)\}\}$", "$1", RegexOptions.Singleline).Trim();
        expression = Regex.Replace(expression, @"\s+", " ");

        if (expression.Contains("||", StringComparison.Ordinal))
        {
            refusals.Add($"  {workflow}: job '{job}' has `if: {guard}` — a disjunction, which this reader does not evaluate.");
            return permissive;
        }

        var clause = permissive;

        foreach (var conjunct in expression.Split("&&", StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()))
        {
            if (Understand(conjunct) is not { } understood)
            {
                refusals.Add($"  {workflow}: job '{job}' has `if: {guard}` — this reader cannot classify `{conjunct}`.");
                return permissive;
            }

            clause = new Clause(
                clause.OnDraft && understood.OnDraft,
                clause.OnReady && understood.OnReady,
                clause.ContinuesPastSkippedNeeds || understood.ContinuesPastSkippedNeeds);
        }

        return clause;
    }

    /// <summary>
    /// The conjunct vocabulary: what a conjunct does to a draft head, to a ready
    /// one, and whether it makes the job survive a skipped dependency.
    /// </summary>
    private static Clause? Understand(string conjunct)
    {
        if (conjunct is "always()" or "!cancelled()" or "! cancelled()")
        {
            return new Clause(OnDraft: true, OnReady: true, ContinuesPastSkippedNeeds: true);
        }

        if (DraftTest.Match(conjunct) is { Success: true } draft)
        {
            var wantsDraft = (draft.Groups["value"].Value == "true") == (draft.Groups["op"].Value == "==");
            return new Clause(wantsDraft, !wantsDraft, ContinuesPastSkippedNeeds: false);
        }

        if (EventNameTest.Match(conjunct) is { Success: true } named)
        {
            var wanted = (named.Groups["event"].Value == "pull_request") == (named.Groups["op"].Value == "==");
            return new Clause(wanted, wanted, ContinuesPastSkippedNeeds: false);
        }

        return null;
    }

    /// <summary>
    /// Whether a job survives to a draft head, dependencies included. GitHub
    /// skips a job whose <c>needs</c> were skipped unless its condition causes it
    /// to continue.
    /// </summary>
    private static bool RunsOnADraft(string name, Dictionary<string, JobFacts> jobs, List<string> refusals, HashSet<string> visiting)
    {
        if (!jobs.TryGetValue(name, out var job))
        {
            refusals.Add($"  a job depends on '{name}', which its workflow does not declare.");
            return false;
        }

        if (!job.OnDraft)
        {
            return false;
        }

        if (job.ContinuesPastSkippedNeeds || job.Needs.Count == 0)
        {
            return true;
        }

        if (!visiting.Add(name))
        {
            refusals.Add($"  job '{name}' is in a `needs` cycle, which this reader does not resolve.");
            return false;
        }

        var reached = job.Needs.All(need => RunsOnADraft(need, jobs, refusals, visiting));
        visiting.Remove(name);
        return reached;
    }

    private static List<string> Needs(YamlNode job) =>
        WorkflowYaml.Child(job, "needs") switch
        {
            YamlSequenceNode sequence => Sequence(sequence),
            YamlScalarNode { Value: not null } scalar => [scalar.Value],
            _ => [],
        };

    private static List<string> Sequence(YamlSequenceNode node) =>
        [.. node.Children.OfType<YamlScalarNode>().Select(child => child.Value!)];

    /// <summary>
    /// The <c>dotnet test</c> commands a job's own steps run, as shell words.
    /// Continuations are joined first: a reader bounded to one physical line
    /// never sees the filter, which lives on the next one.
    /// </summary>
    private static IEnumerable<List<string>> TestCommands(YamlNode job)
    {
        foreach (var step in (WorkflowYaml.Child(job, "steps") as YamlSequenceNode)?.Children ?? [])
        {
            if (WorkflowYaml.Scalar(step, "run") is not { } run)
            {
                continue;
            }

            foreach (var line in run.Replace("\\\n", " ", StringComparison.Ordinal).Split('\n'))
            {
                var words = ShellWord.Matches(line).Select(match => match.Value.Trim('"', '\'')).ToList();
                var at = words.IndexOf("test");

                if (at > 0 && words[at - 1] == "dotnet")
                {
                    yield return words;
                }
            }
        }
    }

    /// <summary>
    /// The project and filter of one <c>dotnet test</c> command. A
    /// <c>--filter</c> value outside the one shape this reader evaluates is
    /// refused: reading an expression partially reports on a filter that is not
    /// the committed one.
    /// </summary>
    private static Selection ReadFilter(string workflow, string job, List<string> words, List<string> refusals)
    {
        var project = words.FirstOrDefault(word => word.EndsWith(".csproj", StringComparison.Ordinal));

        if (project is null)
        {
            refusals.Add($"  {workflow}: job '{job}' runs `dotnet test` naming no .csproj, so which assembly it runs is not read.");
            project = string.Empty;
        }

        var at = words.IndexOf("--filter");

        if (at < 0)
        {
            return new Selection(workflow, job, project, null);
        }

        if (at + 1 >= words.Count)
        {
            refusals.Add($"  {workflow}: job '{job}' passes `--filter` with no value.");
            return new Selection(workflow, job, project, null);
        }

        var value = words[at + 1];

        if (!UnderstoodFilter.IsMatch(value))
        {
            refusals.Add(
                $"  {workflow}: job '{job}' filters on `{value}`, which is not a single "
                + "`FullyQualifiedName~` clause. VSTest also has `!~`, `&`, `|` and other properties, and "
                + "this reader evaluates none of them — an exclusion beside the anchor takes the gate out "
                + "of the job with nothing red.");
            return new Selection(workflow, job, project, null);
        }

        return new Selection(workflow, job, project, value["FullyQualifiedName~".Length..]);
    }
}
