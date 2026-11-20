using System.Globalization;
using System.Runtime.ExceptionServices;
using Spectre.Console;
using Trulic.Cli.Output;
using Trulic.Verification.Mutation;
using ProgressStyle = Trulic.Cli.CliPolicy.ProgressStyle;

namespace Trulic.Cli.Build;

/// <summary>The measurements a build reuses instead of measuring again.</summary>
internal sealed record MutationReuse(int Variants, int Declarations);

/// <summary>
/// Shows a mutation run while it works: a plan line, then a live
/// display on a terminal or a line at each heartbeat in a log, survivors as
/// they arrive under <c>--verbose</c>, and the progress snapshot the language
/// server reads. Only the thread that calls <see cref="Run{T}"/> writes to the
/// console; the run's workers feed <see cref="MutationProgressTally"/>.
/// </summary>
internal sealed class MutationProgressDisplay
{
    private static readonly TimeSpan Refresh = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan FileRefresh = TimeSpan.FromSeconds(1);
    // LspPolicy.MutationProgressIsLive reads a snapshot older than 30 s as stale.
    private static readonly TimeSpan FileHeartbeat = TimeSpan.FromSeconds(5);
    private const int SlowestShown = 5;
    private const int BarWidth = 12;
    // The longest row name ("Looking up variant(s)"), the bar, "100%", the
    // spinner and the gaps between the five columns.
    private const int ReservedWidth = 21 + BarWidth + 4 + 1 + 5;

    private readonly IAnsiConsole _console;
    private readonly MutationProgressTally _tally;
    private readonly TimeProvider _time;
    private readonly ProgressStyle _style;
    private readonly bool _verbose;
    private readonly GitHubActions? _github;
    private readonly string? _progressRoot;
    private readonly MutationReuse _reuse;
    private readonly Func<MutationVariantResult, string> _survivorLine;

    private bool _planWritten;
    private int _linePhase = -1;
    private int _lineTenths;
    private TimeSpan _lastLine;
    private TimeSpan? _lastFile;
    private (string Phase, int Done, int Survived)? _fileState;
    private bool _wroteFile;
    private readonly Dictionary<int, string> _details = [];

    public MutationProgressDisplay(
        IAnsiConsole console,
        MutationProgressTally tally,
        TimeProvider time,
        ProgressStyle style,
        bool verbose,
        GitHubActions? github,
        string? progressRoot,
        MutationReuse reuse,
        Func<MutationVariantResult, string> survivorLine)
    {
        _console = console;
        _tally = tally;
        _time = time;
        _style = style;
        _verbose = verbose;
        _github = github;
        _progressRoot = progressRoot;
        _reuse = reuse;
        _survivorLine = survivorLine;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a worker thread and shows its progress
    /// until it returns. A cancelled run prints what it measured, and the
    /// <see cref="OperationCanceledException"/> reaches the caller.
    /// </summary>
    public T Run<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_github is not null) CliOutput.WriteUnwrapped(_console, GitHubActions.GroupStart("Mutation analysis"));
        try
        {
            var task = new Worker<T>(work);
            // A build with nothing to measure gets no live display.
            var done = false;
            while (!done && _tally.Snapshot().Planned is null) done = task.Wait(Refresh);
            if (_style is ProgressStyle.Variants.Live && _tally.Snapshot().Planned > 0)
            {
                // The loop below is the only writer: Spectre's own refresh thread stays off.
                _console.Progress()
                    .AutoClear(false)
                    .AutoRefresh(false)
                    .HideCompleted(false)
                    .Columns(
                        new TaskDescriptionColumn { Alignment = Justify.Left },
                        new ProgressBarColumn { Width = BarWidth },
                        new PercentageColumn(),
                        new SpinnerColumn(),
                        new DetailColumn(_details))
                    .Start(context =>
                    {
                        var rows = new List<ProgressTask>();
                        while (!task.Wait(Refresh)) LiveTick(context, rows);
                        _tally.Finish();
                        LiveTick(context, rows);
                    });
            }
            else
            {
                while (!task.Wait(Refresh)) Tick();
            }
            var result = task.Result();
            _tally.Finish();
            Tick();
            End(cancelled: false);
            return result;
        }
        catch (OperationCanceledException)
        {
            _tally.Finish();
            Tick();
            End(cancelled: true);
            throw;
        }
        finally
        {
            if (_progressRoot is not null && _wroteFile) MutationProgressFile.DeleteOwn(_progressRoot);
            if (_github is not null) CliOutput.WriteUnwrapped(_console, GitHubActions.GroupEnd);
        }
    }

    /// <summary>The run on a thread of its own, so the caller's thread stays
    /// free to draw. <see cref="Result"/> rethrows what the run threw.</summary>
    private sealed class Worker<T>
    {
        private readonly object _gate = new();
        private bool _finished;
        private T? _result;
        private ExceptionDispatchInfo? _failure;

        public Worker(Func<T> work)
        {
            new Thread(() =>
            {
                try { _result = work(); }
#pragma warning disable CA1031 // Every failure reaches the caller through Result.
                catch (Exception error) { _failure = ExceptionDispatchInfo.Capture(error); }
#pragma warning restore CA1031
                finally
                {
                    lock (_gate)
                    {
                        _finished = true;
                        Monitor.PulseAll(_gate);
                    }
                }
            }) { IsBackground = true, Name = "trulic mutation" }.Start();
        }

        /// <summary>Whether the run ended within <paramref name="timeout"/>.</summary>
        public bool Wait(TimeSpan timeout)
        {
            lock (_gate)
            {
                if (!_finished) Monitor.Wait(_gate, timeout);
                return _finished;
            }
        }

        public T Result()
        {
            lock (_gate)
            {
                while (!_finished) Monitor.Wait(_gate);
            }
            _failure?.Throw();
            return _result!;
        }
    }

    /// <summary>One refresh in a log: the plan line once, a heartbeat line
    /// when <c>CliPolicy.HeartbeatDue</c> says so, new survivors under
    /// <c>--verbose</c>, and the progress snapshot.</summary>
    internal void Tick()
    {
        var snapshot = _tally.Snapshot();
        if (snapshot.Planned is null) return;
        WritePlanAndSurvivors(snapshot);
        if (_style is ProgressStyle.Variants.Lines && snapshot.Planned > 0)
        {
            for (var index = Math.Max(_linePhase, 0); index < snapshot.Phases.Count; index++)
            {
                var phase = snapshot.Phases[index];
                if (index != _linePhase) { _linePhase = index; _lineTenths = 0; }
                var tenths = phase.Items == 0 ? 10 : phase.Done * 10 / phase.Items;
                if (CliPolicy.CliPolicyFunctions.HeartbeatDue(
                        (int)snapshot.Elapsed.TotalSeconds, tenths, _lineTenths, (int)(snapshot.Elapsed - _lastLine).TotalSeconds))
                {
                    _console.MarkupLine(Markup.Escape(HeartbeatLine(snapshot, phase)));
                    _lineTenths = tenths;
                    _lastLine = snapshot.Elapsed;
                }
                // A tenth with no line yet, such as one reached in the quiet
                // start, keeps the cursor on its phase until the line prints.
                if (tenths > _lineTenths) break;
            }
        }
        WriteProgressFile(snapshot);
    }

    private void LiveTick(ProgressContext context, List<ProgressTask> rows)
    {
        var snapshot = _tally.Snapshot();
        WritePlanAndSurvivors(snapshot);
        for (var i = 0; i < snapshot.Phases.Count; i++)
        {
            var phase = snapshot.Phases[i];
            if (i == rows.Count)
                rows.Add(context.AddTask(LiveDescription(phase, snapshot), maxValue: Math.Max(1, phase.Items)));
            var row = rows[i];
            row.Description = LiveDescription(phase, snapshot);
            row.Value = phase.Items == 0 ? 1 : phase.Done;
            lock (_details) _details[row.Id] = LiveDetail(phase, snapshot);
            // Stops the row's spinner; its time comes from the tally either way.
            if (phase.Finished && row.StopTime is null) row.StopTask();
        }
        context.Refresh();
        WriteProgressFile(snapshot);
    }

    private void WritePlanAndSurvivors(MutationProgressSnapshot snapshot)
    {
        if (!_planWritten)
        {
            _planWritten = true;
            _lastLine = snapshot.Elapsed;
            if (snapshot.Planned > 0) _console.MarkupLine(Markup.Escape(PlanLine(snapshot.Planned!.Value, snapshot.Declarations, _reuse)));
        }
        if (!_verbose) return;
        foreach (var survivor in _tally.TakeSurvivors())
            _console.MarkupLine(Markup.Escape(_survivorLine(survivor)));
    }

    private void WriteProgressFile(MutationProgressSnapshot snapshot)
    {
        if (_progressRoot is null || snapshot.Planned is not > 0 || snapshot.Current is not { } phase) return;
        var state = (Verb(phase.Phase), phase.Done, snapshot.Survived);
        var since = _lastFile is { } last ? snapshot.Elapsed - last : TimeSpan.MaxValue;
        if (since < FileRefresh || (since < FileHeartbeat && state == _fileState)) return;
        MutationProgressFile.Write(_progressRoot, MutationProgressFile.ForCurrentProcess(
            _time.GetUtcNow(), Verb(phase.Phase), phase.Done, phase.Items, snapshot.Survived, snapshot.Targets));
        _lastFile = snapshot.Elapsed;
        _fileState = state;
        _wroteFile = true;
    }

    internal void End(bool cancelled)
    {
        var snapshot = _tally.Snapshot();
        if (cancelled)
        {
            var line = CancelLine(snapshot);
            _console.MarkupLine(Markup.Escape(line));
            _github?.AppendStepSummary("### Mutation analysis\n\n" + line + "\n\n");
            return;
        }
        if (!_verbose || snapshot.Planned is not > 0) return;
        _console.MarkupLine(Markup.Escape(PhaseTimesLine(snapshot)));
        _console.MarkupLine("Slowest declarations:");
        foreach (var (target, spent, variants) in _tally.Slowest(SlowestShown))
            _console.MarkupLine(Markup.Escape($"  {Duration(spent),7}  {target}, {variants} variant(s)"));
    }

    /// <summary>The declarations the workers spent the most time on, for
    /// the job summary.</summary>
    public IReadOnlyList<(string Target, TimeSpan Spent, int Variants)> Slowest() => _tally.Slowest(SlowestShown);

    internal static string PlanLine(int variants, int declarations, MutationReuse reuse) =>
        $"Mutation: measuring {variants} variant(s) in {declarations} declaration(s)"
        + (reuse.Variants > 0 ? $", reusing {reuse.Variants} from {reuse.Declarations} unchanged declaration(s)" : "")
        + ".";

    internal static string Verb(MutationPhase phase) => phase switch
    {
        MutationPhase.Prepare => "preparing",
        MutationPhase.Lookup => "looking up",
        MutationPhase.Compile => "compiling",
        MutationPhase.Execute => "running",
        MutationPhase.Assess => "assessing",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };

    private static string Unit(MutationPhase phase) => phase == MutationPhase.Compile ? "batch(es)" : "variant(s)";

    internal static string HeartbeatLine(MutationProgressSnapshot snapshot, MutationPhaseProgress phase)
    {
        var percent = phase.Items == 0 ? 100 : phase.Done * 100 / phase.Items;
        var line = $"Mutation: {Verb(phase.Phase)} {phase.Done}/{phase.Items} {Unit(phase.Phase)} ({percent}%)";
        if (phase.Phase == MutationPhase.Execute && phase.Cached > 0) line += $", {phase.Cached} cached";
        if (snapshot.Assessed > 0) line += "; " + Tally(snapshot);
        line += $"; {Duration(snapshot.Elapsed)} elapsed";
        if (Remaining(phase) is { } left) line += $", about {Duration(left)} left in this phase";
        return line + ".";
    }

    /// <summary>A live row's name, short enough that the bar fits beside it
    /// on an 80-column terminal.</summary>
    internal static string LiveDescription(MutationPhaseProgress phase, MutationProgressSnapshot snapshot) =>
        Markup.Escape(char.ToUpperInvariant(Verb(phase.Phase)[0]) + Verb(phase.Phase)[1..] + " " + Unit(phase.Phase));

    /// <summary>A live row's detail after the bar: the phase's time first,
    /// so a narrow terminal cuts the counts rather than the estimate, then the
    /// cache and tally counts, survivors first. The time comes from the tally, so a finished
    /// phase stops at its own length.</summary>
    internal static string LiveDetail(MutationPhaseProgress phase, MutationProgressSnapshot snapshot)
    {
        var text = Duration(phase.Elapsed);
        if (Remaining(phase) is { } left) text += $", about {Duration(left)} left";
        if (phase.Phase == MutationPhase.Execute && phase.Cached > 0) text += $" · {phase.Cached} cached";
        // Survivors first: on a narrow terminal the count a user acts on is the last to go.
        if (phase.Phase == MutationPhase.Assess && snapshot.Assessed > 0)
            text += $" · {snapshot.Survived} survived, {snapshot.Killed} killed, {snapshot.Equivalent} equivalent";
        return text;
    }

    /// <summary>The detail column: one line, cut with an ellipsis where the
    /// terminal ends.</summary>
    private sealed class DetailColumn(Dictionary<int, string> details) : ProgressColumn
    {
        protected override bool NoWrap => true;

        // A fixed width, so a long detail is cut instead of squeezing the bar.
        public override int? GetColumnWidth(Spectre.Console.Rendering.RenderOptions options) =>
            Math.Max(8, options.ConsoleSize.Width - ReservedWidth);

        public override Spectre.Console.Rendering.IRenderable Render(
            Spectre.Console.Rendering.RenderOptions options, ProgressTask task, TimeSpan deltaTime)
        {
            string? text;
            lock (details) details.TryGetValue(task.Id, out text);
            text ??= "";
            // Spectre wraps text at word breaks whatever its overflow, so the cut is made here.
            var width = GetColumnWidth(options)!.Value;
            if (text.Length > width) text = text[..(width - 1)] + "…";
            return new Text(text);
        }
    }

    internal static string CancelLine(MutationProgressSnapshot snapshot)
    {
        if (snapshot.Planned is null || snapshot.Current is not { } phase)
            return "Mutation cancelled before it measured a variant.";
        return $"Mutation cancelled while {Verb(phase.Phase)} {phase.Done}/{phase.Items} {Unit(phase.Phase)}; "
            + $"{snapshot.Assessed} of {snapshot.Planned} variant(s) assessed"
            + (snapshot.Assessed > 0 ? $" ({Tally(snapshot)})" : "")
            + ". The outcome cache keeps the finished runs it can key for the next build.";
    }

    internal static string PhaseTimesLine(MutationProgressSnapshot snapshot) =>
        "Mutation phases: " + string.Join(", ", snapshot.Phases.Select(p => $"{Verb(p.Phase)} {Duration(p.Elapsed)}")) + ".";

    private static string Tally(MutationProgressSnapshot snapshot) =>
        $"{snapshot.Killed} killed, {snapshot.Survived} survived, {snapshot.Equivalent} equivalent";

    /// <summary>The time the phase needs at its rate so far, once it has run
    /// 5 seconds and finished an item.</summary>
    private static TimeSpan? Remaining(MutationPhaseProgress phase) =>
        phase.Finished || phase.Done == 0 || phase.Done >= phase.Items || phase.Elapsed < TimeSpan.FromSeconds(5)
            ? null
            : TimeSpan.FromTicks(phase.Elapsed.Ticks / phase.Done * (phase.Items - phase.Done));

    internal static string Duration(TimeSpan time) =>
        time.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}h{time.Minutes:00}m")
        : time.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalMinutes}m{time.Seconds:00}s")
        : string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalSeconds}s");
}
