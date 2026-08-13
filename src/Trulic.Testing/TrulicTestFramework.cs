using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Messages;
using Microsoft.Testing.Platform.Requests;
using Microsoft.Testing.Platform.TestHost;
using Trulic.Runtime.Verification;
using Trulic.Testing.Internal;
using Trulic.Verification;

namespace Trulic.Testing;

/// <summary>
/// The Microsoft.Testing.Platform test framework that reports Trulic
/// <c>verify</c> rows (ADR-0025). Each row of the manifest in a referenced
/// domain assembly becomes one navigable test node.
/// </summary>
public sealed class TrulicTestFramework : ITestFramework, IDataProducer
{
    private static readonly Type[] ProducedTypes = { typeof(TestNodeUpdateMessage) };

    private readonly string _probeDirectory;
    private ManifestSweep? _sweep;

    /// <summary>Creates a framework that reads the assemblies beside itself.</summary>
    public TrulicTestFramework()
        : this(AppContext.BaseDirectory)
    {
    }

    /// <summary>Creates a framework that reads <paramref name="probeDirectory"/>.</summary>
    public TrulicTestFramework(string probeDirectory) =>
        _probeDirectory = probeDirectory ?? throw new ArgumentNullException(nameof(probeDirectory));

    /// <inheritdoc />
    public string Uid => nameof(TrulicTestFramework);

    /// <inheritdoc />
    public string Version => typeof(TrulicTestFramework).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    /// <inheritdoc />
    public string DisplayName => "Trulic";

    /// <inheritdoc />
    public string Description => "Reports every Trulic verify row as a test node.";

    /// <inheritdoc />
    public Type[] DataTypesProduced => ProducedTypes;

    /// <inheritdoc />
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    /// <summary>
    /// Reads every manifest beside the test assembly. A session that finds
    /// nothing fails: a run with no rows in it must never be reported as a
    /// passing run (ADR-0025).
    /// </summary>
    public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context)
    {
        var sweep = ManifestSweepBuilder.Sweep(_probeDirectory);
        _sweep = sweep;

        if (!sweep.IsEmpty) return Task.FromResult(new CreateTestSessionResult { IsSuccess = true });

        return Task.FromResult(new CreateTestSessionResult
        {
            IsSuccess = false,
            ErrorMessage = string.Format(
                CultureInfo.InvariantCulture,
                "No assembly in '{0}' carries a Trulic verification manifest, so this session "
                + "has no rows to report. Add a ProjectReference to the domain project that "
                + "holds the .trulic modules.",
                sweep.Directory),
        });
    }

    /// <inheritdoc />
    public async Task ExecuteRequestAsync(ExecuteRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var sweep = _sweep ?? ManifestSweepBuilder.Sweep(_probeDirectory);
            var session = context.Request.Session.SessionUid;

            switch (context.Request)
            {
                case DiscoverTestExecutionRequest discover:
                    await ReportAsync(context, session, sweep, discover.Filter, run: false)
                        .ConfigureAwait(false);
                    break;
                case RunTestExecutionRequest run:
                    await ReportAsync(context, session, sweep, run.Filter, run: true)
                        .ConfigureAwait(false);
                    break;
                default:
                    break;
            }
        }
        finally
        {
            // The platform waits on this notification. Without it the
            // application never exits.
            context.Complete();
        }
    }

    /// <inheritdoc />
    public Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context)
    {
        _sweep = null;
        return Task.FromResult(new CloseTestSessionResult { IsSuccess = true });
    }

    private async Task ReportAsync(
        ExecuteRequestContext context,
        SessionUid session,
        ManifestSweep sweep,
        ITestExecutionFilter? filter,
        bool run)
    {
        var selected = Selection(filter);
        var directory = sweep.Directory;

        foreach (var entry in sweep.Entries)
        {
            var uid = VerificationNodes.Uid(entry.TargetFunction, entry.Name);
            if (!selected(uid)) continue;

            var node = run
                ? VerificationNodes.Executed(entry, Execute(entry, context.CancellationToken), directory)
                : VerificationNodes.Discovered(entry, directory);
            await PublishAsync(context.MessageBus, session, node).ConfigureAwait(false);
        }

        foreach (var descriptor in sweep.Descriptors)
        {
            var uid = VerificationNodes.Uid(descriptor.TargetFunction, descriptor.Name);
            if (!selected(uid)) continue;
            await PublishAsync(
                context.MessageBus, session,
                VerificationNodes.Undischarged(descriptor, directory)).ConfigureAwait(false);
        }

        // Problems are never filtered out. A row that went missing is exactly
        // the row a filter cannot name.
        foreach (var problem in sweep.Problems)
        {
            await PublishAsync(
                context.MessageBus, session,
                VerificationNodes.Problem(problem)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs one entry through the whole executor, not <c>RunSingle</c>.
    /// <c>RunSingle</c> skips the on-failure re-run that captures the
    /// value-level trace (#344), which is the detail a failed row needs most.
    /// </summary>
    private static VerificationResult Execute(VerifyEntry entry, CancellationToken cancellationToken) =>
        VerificationExecutor.Run(new[] { entry }, cancellationToken)[0];

    private Task PublishAsync(IMessageBus bus, SessionUid session, TestNode node) =>
        bus.PublishAsync(this, new TestNodeUpdateMessage(session, node));

    private static Func<string, bool> Selection(ITestExecutionFilter? filter)
    {
        if (filter is not TestNodeUidListFilter list) return _ => true;

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uid in list.TestNodeUids) wanted.Add(uid.Value);
        return wanted.Contains;
    }
}
