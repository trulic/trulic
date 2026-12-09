using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Messages;
using Microsoft.Testing.Platform.Requests;
using Microsoft.Testing.Platform.TestHost;
using Trulic.Testing;

namespace Trulic.Testing.Tests;

/// <summary>
/// Drives a <see cref="TrulicTestFramework"/> through the real
/// <c>ITestFramework</c> contract.
/// <para>
/// The platform builds its session and request contexts itself and keeps their
/// constructors internal, so the harness reflects on them. That is deliberate:
/// the alternative is asserting against a private seam, which would leave the
/// contract the platform actually calls untested. A shape change in the
/// platform fails <see cref="SessionSafetyTests"/> with the constructor it
/// could not find, not with a puzzling null.
/// </para>
/// </summary>
internal static class MtpHarness
{
    public static SessionUid Session { get; } = new("trulic-tests");

    public static CreateTestSessionContext CreateSessionContext(
        CancellationToken cancellationToken = default) =>
        Construct<CreateTestSessionContext>(Session, cancellationToken);

    public static CloseTestSessionContext CloseSessionContext(
        CancellationToken cancellationToken = default) =>
        Construct<CloseTestSessionContext>(Session, cancellationToken);

    public static TestSessionContext SessionContext() =>
        Construct<TestSessionContext>(Session, CancellationToken.None);

    public static async Task<IReadOnlyList<TestNode>> RunAsync(
        TrulicTestFramework framework, ITestExecutionFilter? filter = null)
    {
        var request = filter is null
            ? new RunTestExecutionRequest(SessionContext())
            : new RunTestExecutionRequest(SessionContext(), filter);
        return await ExecuteAsync(framework, request).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<TestNode>> DiscoverAsync(
        TrulicTestFramework framework, ITestExecutionFilter? filter = null)
    {
        var request = filter is null
            ? new DiscoverTestExecutionRequest(SessionContext())
            : new DiscoverTestExecutionRequest(SessionContext(), filter);
        return await ExecuteAsync(framework, request).ConfigureAwait(false);
    }

#pragma warning disable TPEXP
    public static TreeNodeFilter TreeFilter(string expression)
    {
        var ctor = typeof(TreeNodeFilter).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            types: [typeof(string)],
            modifiers: null)
            ?? throw new InvalidOperationException("TreeNodeFilter(string) constructor not found.");
        return (TreeNodeFilter)ctor.Invoke([expression]);
    }
#pragma warning restore TPEXP

    public static async Task<IReadOnlyList<TestNode>> ExecuteAsync(
        TrulicTestFramework framework, IRequest request)
    {
        var bus = new RecordingMessageBus();
        var notifier = new CompletionNotifier();
        var context = new ExecuteRequestContext(request, bus, notifier, CancellationToken.None);
        await framework.ExecuteRequestAsync(context).ConfigureAwait(false);
        Xunit.Assert.True(notifier.Completed,
            "the framework must complete the request or the application never exits");
        return bus.Nodes;
    }

    /// <summary>
    /// Builds a platform type whose constructor the platform keeps internal,
    /// matching parameters by type rather than by position.
    /// </summary>
    private static T Construct<T>(SessionUid session, CancellationToken cancellationToken)
    {
        var constructors = typeof(T).GetConstructors(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        foreach (var constructor in constructors.OrderBy(c => c.GetParameters().Length))
        {
            var parameters = constructor.GetParameters();
            var arguments = new object?[parameters.Length];
            var usable = true;

            for (var i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                if (type == typeof(SessionUid)) arguments[i] = session;
                else if (type == typeof(CancellationToken)) arguments[i] = cancellationToken;
                else if (!type.IsValueType) arguments[i] = null;
                else usable = false;
            }

            if (usable) return (T)constructor.Invoke(arguments);
        }

        throw new InvalidOperationException(
            $"Microsoft.Testing.Platform's '{typeof(T).FullName}' has no constructor this "
            + "harness can call. The platform changed shape; update MtpHarness.");
    }

    private sealed class RecordingMessageBus : IMessageBus
    {
        public List<TestNode> Nodes { get; } = new();

        public Task PublishAsync(IDataProducer dataProducer, IData data)
        {
            if (data is TestNodeUpdateMessage update) Nodes.Add(update.TestNode);
            return Task.CompletedTask;
        }
    }

    private sealed class CompletionNotifier : IExecuteRequestCompletionNotifier
    {
        public bool Completed { get; private set; }

        public void Complete() => Completed = true;
    }
}
