using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.CheckPolicy;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Cli.Commands;

public sealed class CheckCommand : Command<CheckCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[TARGETS]")]
        [Description("Optional declaration or module name(s) to check instead of affected examples")]
        public string[] Targets { get; init; } = [];

        [CommandOption("--callers")]
        [Description("Include examples of rules that transitively depend on the named target(s)")]
        public bool Callers { get; init; }

        [CommandOption("--example <NAME>")]
        [Description("Run only examples whose verify block or attached example has this exact name")]
        public string? Example { get; init; }

        [CommandOption("--line <LINE>")]
        [Description("Run only the example at this source line number")]
        public string? Line { get; init; }

        [CommandOption("--errors-only")]
        [Description("Check parse and semantic errors only, omitting example execution")]
        public bool ErrorsOnly { get; init; }

        [CommandOption("--all")]
        [Description("Select all own examples instead of narrowing to affected edits")]
        public bool All { get; init; }

        [CommandOption("--fresh")]
        [Description("Run selected examples fresh without reusing cached results")]
        public bool Fresh { get; init; }

        [CommandOption("--explain")]
        [Description("Show full selection details, dependency paths, per-example reuse/invalidation reasons and unselected rules")]
        public bool Explain { get; init; }

        [CommandOption("-v|--verbose")]
        [Description("Show every passing and reused example along with selection and invalidation details")]
        public bool Verbose { get; init; }

        [CommandOption("--no-session")]
        [Description("Run directly in this process without the background verification session (or set TRULIC_NO_SESSION=1; manage with 'trulic session status|stop')")]
        public bool NoSession { get; init; }
    }

    private const int DefaultPathPreviewLimit = 12;

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ExecuteWithConsole(
            settings,
            AnsiConsole.Console,
            cancellationToken,
            sessionEngine: null,
            sessionDescription: "direct (in-process)");

    internal static int ExecuteWithConsole(
        Settings settings,
        IAnsiConsole console,
        CancellationToken cancellationToken,
        CheckSessionEngine? sessionEngine = null,
        string? sessionDescription = null)
    {
        var sw = Stopwatch.StartNew();

        var hasLine = settings.Line is not null;
        var parsedLine = 0;
        var validLine = !hasLine
            || (int.TryParse(settings.Line, NumberStyles.None, CultureInfo.InvariantCulture, out parsedLine) && parsedLine > 0);
        var hasBlankTarget = settings.Targets.Any(string.IsNullOrWhiteSpace);
        var hasBlankExample = settings.Example is not null && string.IsNullOrWhiteSpace(settings.Example);

        var issue = CheckPolicyFunctions.ValidateCheckOptions(
            errorsOnly: settings.ErrorsOnly,
            hasTargets: settings.Targets.Length > 0,
            hasBlankTarget: hasBlankTarget,
            includeCallers: settings.Callers,
            hasExample: settings.Example is not null,
            hasBlankExample: hasBlankExample,
            hasLine: hasLine,
            validLine: validLine,
            selectAll: settings.All,
            forceFresh: settings.Fresh);

        if (issue is not CheckOptionsIssue.Variants.Valid)
        {
            var errorText = issue switch
            {
                CheckOptionsIssue.Variants.BlankTarget => "target name cannot be empty.",
                CheckOptionsIssue.Variants.BlankExample => "--example requires a verify block or example name.",
                CheckOptionsIssue.Variants.InvalidLine => "--line requires a positive integer.",
                CheckOptionsIssue.Variants.ErrorsOnlyWithExecutionOptions => "--errors-only cannot be combined with targets or example-execution options.",
                CheckOptionsIssue.Variants.CallersWithoutTarget => "--callers requires at least one named target.",
                CheckOptionsIssue.Variants.AllWithTargets => "--all cannot be combined with named targets.",
                _ => throw new InvalidOperationException($"Unexpected check options issue: {issue}."),
            };
            console.MarkupLine($"[red]Error:[/] {Markup.Escape(errorText)}");
            return 1;
        }

        try
        {
            if (CommandInput.FindSystem(out var noRoot, console.MarkupLine) is not { } system)
                return noRoot;

            int? lineFilter = hasLine ? parsedLine : null;
            if (system.IsWorkspace && !system.HasErrors)
                return ExecuteWorkspace(system, settings, lineFilter, sw, console, sessionEngine, sessionDescription, cancellationToken);

            return ExecuteSingleProject(system, settings, lineFilter, sw, console, sessionEngine, sessionDescription, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            console.MarkupLine("[yellow]Check cancelled.[/]");
            return CompileCommand.CancelledExitCode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            console.MarkupLine($"[red]Check failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static int ExecuteSingleProject(
        TrulicRoot system,
        Settings settings,
        int? lineFilter,
        Stopwatch sw,
        IAnsiConsole console,
        CheckSessionEngine? sessionEngine,
        string? sessionDescription,
        CancellationToken cancellationToken)
    {
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(system.Directory);
        foreach (var diag in system.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null, console);
        if (system.HasErrors)
        {
            console.MarkupLine($"[red]Error:[/] {Markup.Escape(CommandInput.ErrorCause(system))}; aborting the check.");
            return 1;
        }

        var request = new FocusedCheckRequest(
            Targets: settings.Targets,
            IncludeCallers: settings.Callers,
            ExampleFilter: settings.Example,
            LineFilter: lineFilter,
            ErrorsOnly: settings.ErrorsOnly,
            SelectAll: settings.All,
            ForceFresh: settings.Fresh,
            CollectExplanations: settings.Explain || settings.Verbose);

        var result = sessionEngine is not null
            ? sessionEngine.RunProjectOnDisk(system, request, cancellationToken, CliPolicyAdapter.TrustPolicy, sw)
            : FocusedCheck.RunProjectOnDisk(system, request, cancellationToken, CliPolicyAdapter.TrustPolicy, sw);

        return RenderProjectResult(result, system.Directory, system.Config, settings, console, sessionDescription);
    }

    private static int ExecuteWorkspace(
        TrulicRoot workspace,
        Settings settings,
        int? lineFilter,
        Stopwatch sw,
        IAnsiConsole console,
        CheckSessionEngine? sessionEngine,
        string? sessionDescription,
        CancellationToken cancellationToken)
    {
        using var sourceRoot = DiagnosticOutput.WithSourceRoot(workspace.Directory);
        foreach (var diag in workspace.Diagnostics)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null, console);

        var members = CompileCommand.InReferenceOrder(workspace.Members);
        var validMembers = new List<(TrulicRoot Member, string Folder)>(members.Count);
        var anyConfigError = false;
        foreach (var member in members)
        {
            var folder = Path.GetRelativePath(workspace.Directory, member.Directory).Replace('\\', '/');
            foreach (var diag in member.Diagnostics)
                DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null, console);
            if (member.HasErrors)
            {
                console.MarkupLine($"[red]Error:[/] {Markup.Escape(CommandInput.ErrorCause(member))} in member {Markup.Escape(folder)}.");
                anyConfigError = true;
                continue;
            }
            validMembers.Add((member, folder));
        }
        if (anyConfigError)
            return 1;

        // If named targets are given at workspace level, route them across all members first so unknown or
        // cross-member ambiguous names fail cleanly and --callers flows across referenced members.
        Dictionary<TrulicRoot, List<string>>? memberTargets = null;
        HashSet<string>? workspaceCallerRoots = null;
        if (settings.Targets.Length > 0)
        {
            if (!TryRouteWorkspaceTargets(validMembers, settings.Targets, settings.Callers, sessionEngine, cancellationToken,
                    out memberTargets, out workspaceCallerRoots, out var routeError))
            {
                console.MarkupLine($"[red]Error:[/] {Markup.Escape(routeError!)}");
                return 1;
            }
        }

        var outcomes = new List<(string Folder, TrulicRoot Member, FocusedCheckResult Result)>(validMembers.Count);
        var emptySelections = new List<(string Folder, FocusedCheckResult Result)>();
        var zeroExampleMembers = new List<string>();
        foreach (var (member, folder) in validMembers)
        {
            List<string> targetsForMember = [];
            HashSet<string>? callerRoots = null;
            if (settings.Targets.Length > 0)
            {
                if (memberTargets!.TryGetValue(member, out var assigned))
                    targetsForMember = assigned;
                if (settings.Callers && workspaceCallerRoots is { Count: > 0 })
                    callerRoots = workspaceCallerRoots;

                if (targetsForMember.Count == 0 && callerRoots is null)
                    continue;
            }

            var request = new FocusedCheckRequest(
                Targets: targetsForMember,
                IncludeCallers: settings.Callers && targetsForMember.Count > 0,
                ExampleFilter: settings.Example,
                LineFilter: lineFilter,
                ErrorsOnly: settings.ErrorsOnly,
                SelectAll: settings.All,
                ForceFresh: settings.Fresh,
                AdditionalCallerRoots: callerRoots,
                CollectExplanations: settings.Explain || settings.Verbose);

            var result = sessionEngine is not null
                ? sessionEngine.RunProjectOnDisk(member, request, cancellationToken, CliPolicyAdapter.TrustPolicy, sw)
                : FocusedCheck.RunProjectOnDisk(member, request, cancellationToken, CliPolicyAdapter.TrustPolicy, sw);

            // Keep source errors (including warnings promoted to error by config) and target-resolution errors;
            // evaluate empty selections across the whole workspace only when the member has no effective errors.
            var memberHasEffectiveErrors = HasEffectiveErrors(result, member.Config);
            if (!memberHasEffectiveErrors
                && result.SelectionErrorKind is SelectionErrorKind.EmptySelection or SelectionErrorKind.NoExamplesInProject
                && (settings.Targets.Length > 0 || settings.Example is not null || lineFilter is not null))
            {
                emptySelections.Add((folder, result));
                continue;
            }

            // A types-only workspace member with zero examples does not fail a workspace-wide check.
            if (!memberHasEffectiveErrors
                && result.SelectionErrorKind == SelectionErrorKind.NoExamplesInProject
                && settings.Targets.Length == 0
                && settings.Example is null
                && lineFilter is null)
            {
                zeroExampleMembers.Add(folder);
                continue;
            }

            outcomes.Add((folder, member, result));
        }

        if (outcomes.Count == 0)
        {
            if (emptySelections.Count > 0)
            {
                var firstError = emptySelections[0].Result.SelectionError
                    ?? $"No examples matched {string.Join(", ", settings.Targets)}.";
                console.MarkupLine($"[red]Error:[/] {Markup.Escape(firstError)}");
                return 1;
            }
            if (zeroExampleMembers.Count > 0)
            {
                console.MarkupLine("[red]Error:[/] No examples found in this workspace.");
                return 1;
            }
            console.MarkupLine($"[red]Error:[/] No examples matched {Markup.Escape(string.Join(", ", settings.Targets))}.");
            return 1;
        }

        var anyMemberHadAffectedEdits = settings.Targets.Length == 0 && !settings.All && !settings.ErrorsOnly
            && outcomes.Any(o => o.Result.FreshResults.Count > 0 || o.Result.WasWidened);

        var anyFailed = false;
        long? earliestFailureMs = null;
        var totalFresh = 0;
        var totalReused = 0;
        var totalOutsideExamples = 0;
        var totalOutsideRules = 0;

        foreach (var folder in zeroExampleMembers)
        {
            if (settings.Explain || settings.Verbose)
                console.MarkupLine($"[dim]Member {Markup.Escape(folder)}: 0 examples[/]");
        }

        foreach (var (folder, member, result) in outcomes)
        {
            var memberIsUntouchedOther = anyMemberHadAffectedEdits
                && !result.WasWidened
                && result.FreshResults.Count == 0
                && !result.HasAnyFailureOrError;

            if (memberIsUntouchedOther)
            {
                totalOutsideExamples += result.ReusedResults.Count + result.UnselectedExampleCount;
                totalOutsideRules += result.SelectedRules.Count + result.UnselectedRules.Count;
                if (settings.Explain || settings.Verbose)
                    console.MarkupLine($"[dim]Member {Markup.Escape(folder)}: outside selection ({result.ReusedResults.Count} example(s) unchanged)[/]");
                continue;
            }

            console.MarkupLine($"[bold]Member {Markup.Escape(folder)}[/]");
            var memberExit = RenderProjectResult(result, workspace.Directory, member.Config, settings, console, sessionDescription: null, isWorkspaceMember: true);
            if (memberExit != 0) anyFailed = true;
            if (result.FirstActionableFailureMs is { } ms)
                earliestFailureMs = earliestFailureMs is null ? ms : Math.Min(earliestFailureMs.Value, ms);
            totalFresh += result.FreshResults.Count;
            totalReused += result.ReusedResults.Count;
            totalOutsideExamples += result.UnselectedExampleCount;
            totalOutsideRules += result.UnselectedRules.Count;
        }

        var timing = earliestFailureMs is { } firstMs
            ? $"{sw.ElapsedMilliseconds}ms (first failure: {firstMs}ms)"
            : $"{sw.ElapsedMilliseconds}ms";
        if (!settings.ErrorsOnly)
        {
            console.WriteLine(
                $"Workspace summary: {totalFresh} fresh, {totalReused} reused, {totalOutsideExamples} outside selection ({totalOutsideRules} rule(s)). Time: {timing}.");
        }
        if ((settings.Explain || settings.Verbose) && sessionDescription is not null)
            console.WriteLine($"Session: {sessionDescription}");
        console.MarkupLine(anyFailed
            ? "[red]Workspace check failed.[/]"
            : "[green]Workspace check passed[/] (focused run; run 'trulic compile' for the full build).");
        return anyFailed ? 1 : 0;
    }

    private static bool TryRouteWorkspaceTargets(
        List<(TrulicRoot Member, string Folder)> members,
        string[] targets,
        bool includeCallers,
        CheckSessionEngine? sessionEngine,
        CancellationToken cancellationToken,
        out Dictionary<TrulicRoot, List<string>>? assigned,
        out HashSet<string>? callerRoots,
        out string? error)
    {
        var assignedMap = new Dictionary<TrulicRoot, List<string>>();
        var roots = new HashSet<string>(StringComparer.Ordinal);
        assigned = assignedMap;
        callerRoots = roots;
        error = null;

        var moduleOwners = new Dictionary<string, List<(TrulicRoot Member, string Folder)>>(StringComparer.Ordinal);
        var declOwners = new Dictionary<string, List<(TrulicRoot Member, string Folder)>>(StringComparer.Ordinal);
        var shortMatches = new Dictionary<string, List<(string Fqn, TrulicRoot Member, string Folder)>>(StringComparer.Ordinal);
        var declsByModuleAndMember = new Dictionary<(string Module, TrulicRoot Member), List<string>>();
        var externalDeclProjects = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var externalByShort = new Dictionary<string, HashSet<(string Fqn, string ProjectDir)>>(StringComparer.Ordinal);

        static void AddOwner<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            list.Add(value);
        }

        static void AddExternal(
            Dictionary<string, HashSet<string>> declProjects,
            Dictionary<string, HashSet<(string Fqn, string ProjectDir)>> byShort,
            string fqn,
            string shortName,
            string projectDir)
        {
            if (!declProjects.TryGetValue(fqn, out var dirs))
                declProjects[fqn] = dirs = new HashSet<string>(StringComparer.Ordinal);
            dirs.Add(projectDir);
            if (!byShort.TryGetValue(shortName, out var pairs))
                byShort[shortName] = pairs = [];
            pairs.Add((fqn, projectDir));
        }

        var workspaceMemberDirs = members.Select(m => ProjectFolders.Canonical(m.Member.Directory)).ToHashSet(StringComparer.Ordinal);

        foreach (var (member, folder) in members)
        {
            var projects = ProjectBoundaries.For(member);
            if (TryReadOwnDeclsFromWarmSnapshot(member, projects, sessionEngine, out var cachedOwnDecls, out var cachedAllDecls, out var cachedExternalModuleProjects))
            {
                foreach (var (modName, decls) in cachedOwnDecls)
                {
                    AddOwner(moduleOwners, modName, (member, folder));
                    declsByModuleAndMember[(modName, member)] = decls;
                    foreach (var fqn in decls)
                    {
                        AddOwner(declOwners, fqn, (member, folder));
                        var shortName = fqn[(modName.Length + 1)..];
                        AddOwner(shortMatches, shortName, (fqn, member, folder));
                    }
                }
                foreach (var (modName, decls) in cachedAllDecls)
                {
                    if (cachedOwnDecls.ContainsKey(modName)) continue;
                    if (!cachedExternalModuleProjects.TryGetValue(modName, out var extDir)
                        || workspaceMemberDirs.Contains(extDir))
                        continue;
                    foreach (var fqn in decls)
                    {
                        var shortName = fqn[(modName.Length + 1)..];
                        AddExternal(externalDeclProjects, externalByShort, fqn, shortName, extDir);
                    }
                }
                continue;
            }

            var sources = ParseProjectSources(member, projects, cancellationToken);
            var ownPaths = new HashSet<string>(member.Sources.Select(ProjectFolders.Canonical), StringComparer.Ordinal);
            var parsedOwn = new List<ParsedModule>();
            var parsedOwnPaths = new List<string>();
            var parsedExternal = new List<(ParsedModule Module, string Path, ProjectBoundaries.Project Project)>();

            foreach (var src in sources)
            {
                if (src.Module is null) continue;
                var canonical = ProjectFolders.Canonical(src.Path);
                if (ownPaths.Contains(canonical))
                {
                    parsedOwn.Add(src.Module);
                    parsedOwnPaths.Add(src.Path);
                }
                else if (projects?.ProjectOf(src.Path) is { } refProj
                         && !workspaceMemberDirs.Contains(ProjectFolders.Canonical(refProj.Directory)))
                {
                    parsedExternal.Add((src.Module, src.Path, refProj));
                }
            }

            if (parsedOwn.Count > 0)
            {
                var (resolved, _) = ModuleIdentityResolver.Resolve(parsedOwn, parsedOwnPaths, member.Config, member.Directory);
                foreach (var module in resolved)
                {
                    AddOwner(moduleOwners, module.Name, (member, folder));
                    var modDecls = new List<string>();
                    declsByModuleAndMember[(module.Name, member)] = modDecls;
                    if (module.SyntaxTree is not { } tree || Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree) is not { } syntax)
                        continue;
                    foreach (var decl in syntax.Declarations)
                    {
                        if (LogicHasher.DeclName(decl) is not { } name) continue;
                        var fqn = $"{module.Name}.{name}";
                        modDecls.Add(fqn);
                        AddOwner(declOwners, fqn, (member, folder));
                        AddOwner(shortMatches, name, (fqn, member, folder));
                    }
                }
            }

            foreach (var group in parsedExternal.GroupBy(e => e.Project))
            {
                var extDir = ProjectFolders.Canonical(group.Key.Directory);
                var groupMods = group.Select(e => e.Module).ToList();
                var groupPaths = group.Select(e => e.Path).ToList();
                var (resolved, _) = ModuleIdentityResolver.Resolve(groupMods, groupPaths, group.Key.Config, group.Key.Directory);
                foreach (var module in resolved)
                {
                    if (module.SyntaxTree is not { } tree || Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree) is not { } syntax)
                        continue;
                    foreach (var decl in syntax.Declarations)
                    {
                        if (LogicHasher.DeclName(decl) is not { } name) continue;
                        var fqn = $"{module.Name}.{name}";
                        AddExternal(externalDeclProjects, externalByShort, fqn, name, extDir);
                    }
                }
            }
        }

        void Assign(TrulicRoot owner, string target)
        {
            if (!assignedMap.TryGetValue(owner, out var list))
                assignedMap[owner] = list = [];
            list.Add(target);
        }

        foreach (var target in targets)
        {
            if (moduleOwners.TryGetValue(target, out var modOwners))
            {
                var distinctOwners = modOwners.DistinctBy(o => o.Member).OrderBy(o => o.Folder, StringComparer.Ordinal).ToList();
                if (distinctOwners.Count > 1)
                {
                    error = $"Ambiguous module '{target}' found in multiple workspace members: {string.Join(", ", distinctOwners.Select(o => o.Folder))}. Run 'trulic check' inside the target member folder.";
                    return false;
                }
                var onlyOwner = distinctOwners[0].Member;
                if (includeCallers && declsByModuleAndMember.TryGetValue((target, onlyOwner), out var decls))
                {
                    foreach (var decl in decls)
                    {
                        if (externalDeclProjects.TryGetValue(decl, out var collidingExt) && collidingExt.Count > 0)
                        {
                            var allLocations = new[] { distinctOwners[0].Folder }.Concat(collidingExt).OrderBy(s => s, StringComparer.Ordinal);
                            error = $"Ambiguous declaration '{decl}' in module '{target}' found in multiple projects: {string.Join(", ", allLocations)}. Run 'trulic check' inside the target member folder.";
                            return false;
                        }
                        roots.Add(decl);
                    }
                }
                Assign(onlyOwner, target);
                continue;
            }
            if (declOwners.TryGetValue(target, out var dOwners))
            {
                var distinctOwners = dOwners.DistinctBy(o => o.Member).OrderBy(o => o.Folder, StringComparer.Ordinal).ToList();
                if (distinctOwners.Count > 1)
                {
                    error = $"Ambiguous declaration '{target}' found in multiple workspace members: {string.Join(", ", distinctOwners.Select(o => o.Folder))}. Run 'trulic check' inside the target member folder.";
                    return false;
                }
                if (includeCallers && externalDeclProjects.TryGetValue(target, out var collidingExt) && collidingExt.Count > 0)
                {
                    var allLocations = new[] { distinctOwners[0].Folder }.Concat(collidingExt).OrderBy(s => s, StringComparer.Ordinal);
                    error = $"Ambiguous declaration '{target}' found in multiple projects: {string.Join(", ", allLocations)}. Run 'trulic check' inside the target member folder.";
                    return false;
                }
                Assign(distinctOwners[0].Member, target);
                if (includeCallers) roots.Add(target);
                continue;
            }
            if (externalDeclProjects.TryGetValue(target, out var extDirs))
            {
                if (extDirs.Count > 1)
                {
                    var sortedDirs = extDirs.OrderBy(d => d, StringComparer.Ordinal);
                    error = $"Ambiguous declaration '{target}' found in multiple referenced projects: {string.Join(", ", sortedDirs)}. Run 'trulic check' inside the target member folder.";
                    return false;
                }
                if (includeCallers)
                {
                    roots.Add(target);
                    continue;
                }
                error = $"'{target}' belongs to a referenced project outside this workspace. Use --callers to check its callers.";
                return false;
            }
            if (shortMatches.TryGetValue(target, out var matches))
            {
                var distinct = matches
                    .DistinctBy(m => (m.Fqn, m.Member))
                    .OrderBy(m => m.Fqn, StringComparer.Ordinal)
                    .ThenBy(m => m.Folder, StringComparer.Ordinal)
                    .ToList();
                if (distinct.Count == 1
                    && (!includeCallers || !externalByShort.TryGetValue(target, out var extShortCollisions) || extShortCollisions.Count == 0))
                {
                    Assign(distinct[0].Member, distinct[0].Fqn);
                    if (includeCallers) roots.Add(distinct[0].Fqn);
                    continue;
                }
                var allCandidates = distinct.Select(m => $"{m.Fqn} ({m.Folder})").ToList();
                if (includeCallers && externalByShort.TryGetValue(target, out var extraExt))
                    allCandidates.AddRange(extraExt.OrderBy(e => e.Fqn, StringComparer.Ordinal).ThenBy(e => e.ProjectDir, StringComparer.Ordinal).Select(e => $"{e.Fqn} ({e.ProjectDir})"));
                var duplicateFqn = distinct.GroupBy(m => m.Fqn, StringComparer.Ordinal).Any(g => g.Count() > 1)
                    || (includeCallers && externalByShort.ContainsKey(target));
                var labels = duplicateFqn
                    ? allCandidates
                    : distinct.Select(m => m.Fqn);
                error = $"Ambiguous declaration '{target}'. Specify one of: {string.Join(", ", labels)}.";
                return false;
            }
            if (includeCallers && externalByShort.TryGetValue(target, out var extMatches) && extMatches.Count > 0)
            {
                var distinct = extMatches
                    .OrderBy(e => e.Fqn, StringComparer.Ordinal)
                    .ThenBy(e => e.ProjectDir, StringComparer.Ordinal)
                    .ToList();
                if (distinct.Count == 1)
                {
                    roots.Add(distinct[0].Fqn);
                    continue;
                }
                var duplicateFqn = distinct.GroupBy(e => e.Fqn, StringComparer.Ordinal).Any(g => g.Count() > 1);
                var labels = duplicateFqn
                    ? distinct.Select(e => $"{e.Fqn} ({e.ProjectDir})")
                    : distinct.Select(e => e.Fqn);
                error = $"Ambiguous declaration '{target}'. Specify one of: {string.Join(", ", labels)}.";
                return false;
            }
            error = $"Unknown declaration or module '{target}'.";
            return false;
        }
        return true;
    }

    private static bool TryReadOwnDeclsFromWarmSnapshot(
        TrulicRoot member,
        ProjectBoundaries? projects,
        CheckSessionEngine? sessionEngine,
        out Dictionary<string, List<string>> ownDecls,
        out Dictionary<string, List<string>> allDecls,
        out Dictionary<string, string> externalModuleProjects)
    {
        ownDecls = [];
        allDecls = [];
        externalModuleProjects = new Dictionary<string, string>(StringComparer.Ordinal);
        var loaded = sessionEngine is not null
            ? sessionEngine.LoadSnapshotFor(member.Directory)
            : CheckSnapshotStore.Load(member.Directory);
        if (loaded.Status != SnapshotLoadStatus.Ok || loaded.Snapshot is not { } snapshot)
            return false;
        if (!CheckSnapshotStore.IsOfThisToolchain(snapshot)
            || !snapshot.Complete
            || !string.Equals(snapshot.ConfigFingerprint, CheckSnapshotStore.ComputeConfigFingerprint(member.Directory, member.Config, projects), StringComparison.Ordinal))
            return false;

        var referenceFiles = projects?.ReferenceFiles.ToArray() ?? [];
        var allPaths = referenceFiles.Length > 0 ? [.. member.Sources, .. referenceFiles] : member.Sources.ToArray();
        if (snapshot.FileHashes.Count != allPaths.Length)
            return false;

        foreach (var path in allPaths)
        {
            var canonical = ProjectFolders.Canonical(path);
            if (!snapshot.FileHashes.TryGetValue(canonical, out var expectedHash)
                || !string.Equals(expectedHash, HostSourceStamps.HashFile(canonical), StringComparison.Ordinal))
                return false;
        }

        if (projects is not null)
        {
            foreach (var (canonical, modName) in snapshot.FileToModule)
            {
                if (snapshot.OwnModuleDeclarations.ContainsKey(modName)) continue;
                if (projects.ProjectOf(canonical) is { } refProj)
                    externalModuleProjects[modName] = ProjectFolders.Canonical(refProj.Directory);
            }
            foreach (var modName in snapshot.AllModuleDeclarations.Keys)
            {
                if (!snapshot.OwnModuleDeclarations.ContainsKey(modName) && !externalModuleProjects.ContainsKey(modName))
                    return false;
            }
        }

        ownDecls = snapshot.OwnModuleDeclarations;
        allDecls = snapshot.AllModuleDeclarations;
        return true;
    }

    private static bool HasEffectiveErrors(FocusedCheckResult result, TrulicProjectConfig config) =>
        result.StoppedBySourceErrors
        || TrulicProjectConfigLoader.ApplyOverrides(result.ModuleDiagnostics, config)
            .Any(m => m.Diagnostic.Severity == DiagnosticSeverity.Error);

    private static ParsedSource[] ParseProjectSources(
        TrulicRoot system, ProjectBoundaries? projects, CancellationToken cancellationToken)
    {
        var referenceFiles = projects?.ReferenceFiles.ToArray() ?? [];
        var allPaths = referenceFiles.Length > 0
            ? [.. system.Sources, .. referenceFiles]
            : system.Sources.ToArray();

        var parsed = new ParsedSource[allPaths.Length];
        if (allPaths.Length >= 4)
        {
            Parallel.For(0, allPaths.Length, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                var path = allPaths[i];
                parsed[i] = ParsedSource.Parse(path, File.ReadAllText(path));
            });
        }
        else
        {
            for (var i = 0; i < allPaths.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = allPaths[i];
                parsed[i] = ParsedSource.Parse(path, File.ReadAllText(path));
            }
        }
        return parsed;
    }

    private static int RenderProjectResult(
        FocusedCheckResult result,
        string displayRoot,
        TrulicProjectConfig config,
        Settings settings,
        IAnsiConsole console,
        string? sessionDescription = null,
        bool isWorkspaceMember = false)
    {
        var attributed = TrulicProjectConfigLoader.ApplyOverrides(result.ModuleDiagnostics, config)
            .Select(m =>
            {
                string? sourceFile = null;
                if (m.Diagnostic.SourceFile is { Length: > 0 } diagFile)
                    sourceFile = Path.IsPathRooted(diagFile) ? Path.GetRelativePath(displayRoot, diagFile) : diagFile;
                else if (m.ModuleName is not null && result.ModuleFiles.TryGetValue(m.ModuleName, out var f))
                    sourceFile = Path.GetRelativePath(displayRoot, f);
                return (m.Diagnostic, SourceFile: sourceFile);
            })
            .ToList();

        foreach (var (diag, sourceFile) in attributed)
            DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile, console);

        var hasDiagnosticErrors = attributed.Any(a => a.Diagnostic.Severity == DiagnosticSeverity.Error);

        if (result.SelectionErrorKind != SelectionErrorKind.None)
        {
            if (hasDiagnosticErrors
                && result.SelectionErrorKind is SelectionErrorKind.EmptySelection or SelectionErrorKind.NoExamplesInProject)
            {
                if (!isWorkspaceMember)
                    console.MarkupLine("[red]Check failed[/] (source errors).");
                return 1;
            }
            console.MarkupLine($"[red]Error:[/] {Markup.Escape(result.SelectionError ?? "invalid selection.")}");
            return 1;
        }

        console.MarkupLine($"Scope: [bold]{Markup.Escape(result.ScopeSummary)}[/]");

        if (result.WasWidened && result.WidenedReason is not null && !result.ScopeSummary.Contains(result.WidenedReason, StringComparison.Ordinal))
            console.MarkupLine($"  Widened: {Markup.Escape(result.WidenedReason)}");

        if (result.ErrorsOnly)
        {
            var failed = result.StoppedBySourceErrors || hasDiagnosticErrors;
            WriteOmittedChecks(console, result.OmittedChecks);
            if ((settings.Explain || settings.Verbose) && sessionDescription is not null)
                console.WriteLine($"Session: {sessionDescription}");
            WriteTiming(console, result.ElapsedMs, result.FirstActionableFailureMs);
            if (!isWorkspaceMember)
            {
                console.MarkupLine(failed
                    ? "[red]Check failed[/] (source errors)."
                    : "[green]Check passed[/] (source errors only; run 'trulic compile' for the full build).");
            }
            return failed ? 1 : 0;
        }

        if (result.StoppedBySourceErrors)
        {
            WriteOmittedChecks(console, result.OmittedChecks);
            if ((settings.Explain || settings.Verbose) && sessionDescription is not null)
                console.WriteLine($"Session: {sessionDescription}");
            WriteTiming(console, result.ElapsedMs, result.FirstActionableFailureMs);
            if (!isWorkspaceMember)
                console.MarkupLine("[red]Check failed[/] (source errors).");
            return 1;
        }

        // Render selection explanations (dependency paths for affected / caller rules, or full detail under --explain / -v).
        var explainAll = settings.Explain || settings.Verbose;
        var explainedRules = result.SelectedRules
            .Where(r => explainAll || r.Kind is
                SelectionReasonKind.Edited
                or SelectionReasonKind.Dependency
                or SelectionReasonKind.ExampleEdited
                or SelectionReasonKind.ExampleDependency
                or SelectionReasonKind.NewExample
                or SelectionReasonKind.Caller)
            .ToList();
        if (explainedRules.Count > 0)
        {
            var limit = explainAll ? explainedRules.Count : DefaultPathPreviewLimit;
            for (var i = 0; i < Math.Min(limit, explainedRules.Count); i++)
            {
                var r = explainedRules[i];
                var pathText = FormatSelectionReason(r);
                console.MarkupLine($"  [dim]{Markup.Escape(pathText)}[/]");
            }
            if (explainedRules.Count > limit)
                console.MarkupLine($"  [dim]... and {explainedRules.Count - limit} more rule(s) (pass --explain to list all)[/]");
        }

        if (explainAll && result.ExampleExplanations.Count > 0)
        {
            var recomputed = result.ExampleExplanations.Where(e => e.Kind != Trulic.Verification.CheckInvalidationKind.Reused).ToList();
            var reused = result.ExampleExplanations.Where(e => e.Kind == Trulic.Verification.CheckInvalidationKind.Reused).ToList();
            if (recomputed.Count > 0)
            {
                console.MarkupLine($"  [dim]Recomputed ({recomputed.Count}):[/]");
                foreach (var ex in recomputed)
                {
                    var loc = DiagnosticOutput.Position(ResultOutput.Relative(displayRoot, ex.SourceFile), ex.Line, ex.Column);
                    console.MarkupLine($"    [dim]{Markup.Escape(loc)} {Markup.Escape(ex.DisplayLabel)} — {Markup.Escape(ex.Reason)}[/]");
                }
            }
            if (reused.Count > 0)
            {
                console.MarkupLine($"  [dim]Reused ({reused.Count}):[/]");
                foreach (var ex in reused)
                {
                    var loc = DiagnosticOutput.Position(ResultOutput.Relative(displayRoot, ex.SourceFile), ex.Line, ex.Column);
                    console.MarkupLine($"    [dim]{Markup.Escape(loc)} {Markup.Escape(ex.DisplayLabel)} — {Markup.Escape(ex.Reason)}[/]");
                }
            }
        }

        if (explainAll && result.UnselectedRules.Count > 0)
        {
            console.MarkupLine($"  [dim]Outside selection: {Markup.Escape(string.Join(", ", result.UnselectedRules))}[/]");
        }

        // Render fresh results (failures first, then any other non-passing or verbose passing results).
        var disclosure = new Lazy<DocDiagnosticRedaction>(() => new DocDiagnosticRedaction(result.Modules));
        foreach (var failure in result.FreshFailures.Values)
            ResultOutput.RenderResult(failure.Display, displayRoot, failure.Title, console);

        foreach (var r in result.FreshResults)
        {
            if (result.FreshFailures.ContainsKey(r) || (!settings.Verbose && !ResultOutput.PrintsByDefault(r)))
                continue;
            if (disclosure.Value.ProtectsImplementation(r.TargetFunction))
            {
                ResultOutput.RenderResult(r with
                {
                    Message = null, Help = null, Actual = null, Expected = null, Trace = null, CrossCheck = null,
                }, displayRoot, r.TargetFunction, console);
                continue;
            }
            ResultOutput.RenderResult(result.WithheldFresh.GetValueOrDefault(r, r), displayRoot, console: console);
        }

        // Render reused failures always (so an unfixed failure is never hidden) and reused passes when -v is set.
        foreach (var reused in result.ReusedResults)
        {
            if (reused.State == VerificationState.Verified && !settings.Verbose)
                continue;
            RenderReused(console, reused, displayRoot);
        }

        // Tally fresh vs reused vs outside selection.
        var (freshVerified, freshFailed, freshUnverified, freshRefused) = CountStates(result.FreshResults.Select(r => r.State));
        var (reusedVerified, reusedFailed, reusedUnverified, reusedRefused) = CountStates(result.ReusedResults.Select(r => r.State));

        console.WriteLine($"Fresh: {result.FreshResults.Count} ran ({FormatStateCounts(freshVerified, freshFailed, freshUnverified, freshRefused)})");
        console.WriteLine($"Reused: {result.ReusedResults.Count} current ({FormatStateCounts(reusedVerified, reusedFailed, reusedUnverified, reusedRefused)})");
        console.WriteLine($"Outside selection: {result.UnselectedExampleCount} example(s) in {result.UnselectedRules.Count} rule(s)");
        WriteOmittedChecks(console, result.OmittedChecks);
        if (explainAll && sessionDescription is not null)
            console.WriteLine($"Session: {sessionDescription}");
        WriteTiming(console, result.ElapsedMs, result.FirstActionableFailureMs);

        var failOnStates = config.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        var failOnRefused = failOnStates.Contains("refused");
        var totalRefused = freshRefused + reusedRefused;
        var exitCode = (int)CheckPolicyFunctions.CheckExitCode(
            hasSourceErrors: hasDiagnosticErrors,
            hasSelectionError: false,
            failed: freshFailed + reusedFailed,
            unverified: freshUnverified + reusedUnverified,
            refused: totalRefused,
            failOnRefused: failOnRefused);

        if (!isWorkspaceMember)
        {
            if (exitCode == 0)
            {
                var excludedNote = totalRefused > 0 && !failOnRefused
                    ? "; refused rows excluded by verify.failOn"
                    : "";
                console.MarkupLine($"[green]Check passed[/] (focused run{excludedNote}; run 'trulic compile' for the full build).");
            }
            else
            {
                console.MarkupLine("[red]Check failed.[/]");
            }
        }
        return exitCode;
    }

    private static string FormatSelectionReason(CheckSelectionReason r)
    {
        var counts = r.ReusedCount > 0
            ? $"{r.FreshCount} fresh, {r.ReusedCount} reused"
            : $"{r.FreshCount} fresh";

        if (r.DependencyPath.Count > 1)
        {
            var arrowPath = string.Join(" -> ", r.DependencyPath);
            var suffix = r.Kind == SelectionReasonKind.ExampleDependency ? " via example" : "";
            return $"{arrowPath}{suffix} ({counts})";
        }

        var tag = r.Kind switch
        {
            SelectionReasonKind.Edited => "edited",
            SelectionReasonKind.Dependency => "dependency",
            SelectionReasonKind.ExampleEdited => "example edited",
            SelectionReasonKind.ExampleDependency => "example dependency",
            SelectionReasonKind.NewExample => "new example",
            SelectionReasonKind.Requested => "requested",
            SelectionReasonKind.Caller => "caller",
            SelectionReasonKind.Widened => "widened",
            SelectionReasonKind.Unchanged => "current",
            SelectionReasonKind.All => "all",
            _ => throw new ArgumentOutOfRangeException(nameof(r), r.Kind, null),
        };
        return $"{r.Rule} ({tag}; {counts})";
    }

    private static void RenderReused(IAnsiConsole console, CachedCheckEntry entry, string rootDirectory)
    {
        var (color, label) = entry.State switch
        {
            VerificationState.Verified => ("green", "REUSED PASS"),
            VerificationState.Failed => ("red", "REUSED FAIL"),
            VerificationState.Unverified => ("red", "REUSED UNV "),
            VerificationState.Refused => ("yellow", "REUSED REF "),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.State, null),
        };

        var loc = DiagnosticOutput.Position(ResultOutput.Relative(rootDirectory, entry.SourceFile), entry.Line, entry.Column);
        var title = entry.IsProtected
            ? $"{entry.TargetFunction} ({entry.Line},{entry.Column})"
            : entry.DisplayTitle ?? entry.EntryName;
        console.MarkupLine(
            $"  [{color}]{label}[/] [dim]{Markup.Escape(loc)}[/] {Markup.Escape(title)}");
        if (entry.State == VerificationState.Failed && (entry.Actual is not null || entry.Expected is not null))
        {
            console.MarkupLine($"       expected [green]{Markup.Escape(entry.Expected ?? "?")}[/]");
            console.MarkupLine($"       actual   [red]{Markup.Escape(entry.Actual ?? "?")}[/]");
        }
        if (entry.Message is not null && entry.State != VerificationState.Verified)
        {
            console.MarkupLine($"       {Markup.Escape(entry.Message).Replace("\n", "\n       ", StringComparison.Ordinal)}");
            if (entry.Help is not null)
                console.MarkupLine($"       {Markup.Escape(entry.Help).Replace("\n", "\n       ", StringComparison.Ordinal)}");
        }
    }

    private static (int Verified, int Failed, int Unverified, int Refused) CountStates(IEnumerable<VerificationState> states)
    {
        var v = 0; var f = 0; var u = 0; var r = 0;
        foreach (var state in states)
        {
            switch (state)
            {
                case VerificationState.Verified: v++; break;
                case VerificationState.Failed: f++; break;
                case VerificationState.Unverified: u++; break;
                case VerificationState.Refused: r++; break;
                default: throw new ArgumentOutOfRangeException(nameof(states), state, null);
            }
        }
        return (v, f, u, r);
    }

    private static string FormatStateCounts(int verified, int failed, int unverified, int refused)
    {
        var parts = new List<string>(4) { $"{verified} passed" };
        if (failed > 0) parts.Add($"{failed} failed");
        if (unverified > 0) parts.Add($"{unverified} unverified");
        if (refused > 0) parts.Add($"{refused} refused");
        return string.Join(", ", parts);
    }

    private static void WriteOmittedChecks(IAnsiConsole console, IReadOnlyList<string> omitted) =>
        console.WriteLine($"Omitted checks: {string.Join(", ", omitted)}");

    private static void WriteTiming(IAnsiConsole console, long elapsedMs, long? firstFailureMs)
    {
        if (firstFailureMs is { } first)
            console.WriteLine($"Time: {elapsedMs}ms (first failure: {first}ms)");
        else
            console.WriteLine($"Time: {elapsedMs}ms");
    }
}
