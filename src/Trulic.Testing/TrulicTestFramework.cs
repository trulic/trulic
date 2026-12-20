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
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing.Internal;
using Trulic.Verification;

namespace Trulic.Testing;

public sealed class TrulicTestFramework : ITestFramework, IDataProducer
{
    private static readonly Type[] ProducedTypes = { typeof(TestNodeUpdateMessage) };

    private readonly string _probeDirectory;
    private ManifestSweep? _sweep;

    public TrulicTestFramework()
        : this(AppContext.BaseDirectory)
    {
    }

    public TrulicTestFramework(string probeDirectory) =>
        _probeDirectory = probeDirectory ?? throw new ArgumentNullException(nameof(probeDirectory));

    public string Uid => nameof(TrulicTestFramework);

    public string Version => typeof(TrulicTestFramework).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public string DisplayName => "Trulic";

    public string Description => "Reports every Trulic verify row as a test node.";

    public Type[] DataTypesProduced => ProducedTypes;

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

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
                + "has no rows to report. Check two causes. A missing reference: add a "
                + "ProjectReference to the domain project that holds the .trulic modules. A "
                + "production build: the domain project omits the manifest when "
                + "TrulicProductionEmit is true, the default in Release. For a verification run, "
                + "rebuild with -c Debug, or with -p:TrulicProductionEmit=false.",
                sweep.Directory),
        });
    }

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
            context.Complete();
        }
    }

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
        var uidFilter = UidSelection(filter);
#pragma warning disable TPEXP // TreeNodeFilter is Microsoft.Testing.Platform's public --treenode-filter contract.
        var treeFilter = filter as TreeNodeFilter;
#pragma warning restore TPEXP
        var directory = sweep.Directory;

        foreach (var entry in sweep.Entries)
        {
            var uid = VerificationNodes.Uid(entry.TargetFunction, entry.Name);
            if (!uidFilter(uid)) continue;

            var discovered = VerificationNodes.Discovered(entry, directory);
#pragma warning disable TPEXP
            if (treeFilter is not null
                && !treeFilter.MatchesFilter(
                    VerificationNodes.TreeNodePath(discovered, sweep.AssemblyNameOf(uid)),
                    discovered.Properties))
            {
                continue;
            }
#pragma warning restore TPEXP

            var node = run
                ? VerificationNodes.Executed(entry, Execute(entry, context.CancellationToken), directory)
                : discovered;
            await PublishAsync(context.MessageBus, session, node).ConfigureAwait(false);
        }

        foreach (var descriptor in sweep.Descriptors)
        {
            var uid = VerificationNodes.Uid(descriptor.TargetFunction, descriptor.Name);
            if (!uidFilter(uid)) continue;

            var node = VerificationNodes.Undischarged(descriptor, directory);
#pragma warning disable TPEXP
            if (treeFilter is not null
                && !treeFilter.MatchesFilter(
                    VerificationNodes.TreeNodePath(node, sweep.AssemblyNameOf(uid)),
                    node.Properties))
            {
                continue;
            }
#pragma warning restore TPEXP

            await PublishAsync(context.MessageBus, session, node).ConfigureAwait(false);
        }

        foreach (var problem in sweep.Problems)
        {
            await PublishAsync(
                context.MessageBus, session,
                VerificationNodes.Problem(problem)).ConfigureAwait(false);
        }
    }

    private static VerificationResult Execute(VerifyEntry entry, CancellationToken cancellationToken) =>
        VerificationExecutor.Run(new[] { entry }, cancellationToken)[0];

    private Task PublishAsync(IMessageBus bus, SessionUid session, TestNode node) =>
        bus.PublishAsync(this, new TestNodeUpdateMessage(session, node));

    private static Func<string, bool> UidSelection(ITestExecutionFilter? filter)
    {
        if (filter is not TestNodeUidListFilter list) return _ => true;

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uid in list.TestNodeUids) wanted.Add(uid.Value);
        return wanted.Contains;
    }
}
