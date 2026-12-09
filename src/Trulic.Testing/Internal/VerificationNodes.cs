using System;
using System.Globalization;
using System.Text;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;
using PolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Testing.Internal;

internal static class VerificationNodes
{
    private const string CaseMarker = "_Case";

    private const string FrameworkNamespace = "Trulic.Testing";

    private const string UntargetedType = "Untargeted";
    private const string DiscoveryType = "Discovery";

    public static string Uid(string targetFunction, string name) =>
        string.IsNullOrEmpty(targetFunction) ? name : $"{targetFunction}:{name}";

    public static string DisplayName(string block, string name)
    {
        var title = string.IsNullOrWhiteSpace(block) ? name : block;
        var index = CaseIndex(name);
        return index is null
            ? title
            : string.Format(CultureInfo.InvariantCulture, "{0} (case {1})", title, index.Value);
    }

    public static TestNodeStateProperty StateProperty(VerificationState state, string explanation)
    {
        var outcome = PolicyFunctions.TestNodeOutcome(state.ToPolicy());
        return outcome switch
        {
            "Passed" => new PassedTestNodeStateProperty(explanation),
            "Failed" => new FailedTestNodeStateProperty(explanation),
            "Error" => new ErrorTestNodeStateProperty(explanation),
            "Skipped" => new SkippedTestNodeStateProperty(explanation),
            _ => throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                "VerificationPolicy.TestNodeOutcome returned '{0}', which this framework "
                + "has no test node state for.",
                outcome)),
        };
    }

    public static TestNode Discovered(VerifyEntry entry, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var node = Locate(
            entry.TargetFunction, entry.Name,
            DisplayName(entry.Block, entry.Name),
            entry.SourceFile, entry.Line, entry.Column, baseDirectory);
        node.Properties.Add(DiscoveredTestNodeStateProperty.CachedInstance);
        return node;
    }

    public static TestNode Executed(
        VerifyEntry entry, VerificationResult result, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(result);
        var node = Locate(
            entry.TargetFunction, entry.Name,
            DisplayName(entry.Block, entry.Name),
            entry.SourceFile, entry.Line, entry.Column, baseDirectory);
        node.Properties.Add(StateProperty(result.State, Explain(entry, result, baseDirectory)));
        return node;
    }

    public static TestNode Undischarged(ClaimDescriptor descriptor, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var node = Locate(
            descriptor.TargetFunction, descriptor.Name,
            DisplayName(descriptor.Block, descriptor.Name),
            descriptor.SourceFile, descriptor.Line, descriptor.Column, baseDirectory);
        node.Properties.Add(new SkippedTestNodeStateProperty(
            "This forall claim needs the solver or the sampler, which the manifest does not carry. "
            + "Run `trulic compile` to discharge it."));
        return node;
    }

    public static TestNode Problem(DiscoveryProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var node = new TestNode
        {
            Uid = new TestNodeUid($"trulic-discovery:{problem.Subject}"),
            DisplayName = string.Format(
                CultureInfo.InvariantCulture, "Trulic discovery: {0}", problem.Subject),
        };
        node.Properties.Add(Identify(FrameworkNamespace, DiscoveryType, problem.Subject));
        node.Properties.Add(new ErrorTestNodeStateProperty(problem.Message));
        return node;
    }

    internal static string TreeNodePath(TestNode node, string assemblyName)
    {
        var id = node.Properties.Single<TestMethodIdentifierProperty>();
        return string.IsNullOrEmpty(assemblyName)
            ? $"/{id.Namespace}/{id.TypeName}/{id.MethodName}"
            : $"/{assemblyName}/{id.Namespace}/{id.TypeName}/{id.MethodName}";
    }

    private static TestMethodIdentifierProperty MethodIdentifier(
        string targetFunction, string name)
    {
        if (targetFunction.StartsWith("check:", StringComparison.Ordinal)) targetFunction = targetFunction[6..];
        var dot = targetFunction.LastIndexOf('.');
        var module = dot > 0 ? targetFunction[..dot] : string.Empty;
        var declaration = dot >= 0 ? targetFunction[(dot + 1)..] : targetFunction;

        return Identify(
            module.Length == 0 ? FrameworkNamespace : module,
            declaration.Length == 0 ? UntargetedType : declaration,
            name);
    }

    private static TestMethodIdentifierProperty Identify(
        string moduleNamespace, string typeName, string methodName) =>
        new(string.Empty, moduleNamespace, typeName, methodName, 0,
            Array.Empty<string>(), string.Empty);

    private static TestNode Locate(
        string targetFunction, string name, string displayName,
        string sourceFile, int line, int column, string baseDirectory)
    {
        var node = new TestNode
        {
            Uid = new TestNodeUid(Uid(targetFunction, name)),
            DisplayName = displayName,
        };
        node.Properties.Add(MethodIdentifier(targetFunction, name));

        if (!string.IsNullOrEmpty(sourceFile))
        {
            var position = new LinePosition(line, column);
            node.Properties.Add(new TestFileLocationProperty(
                SourceFileLocator.Resolve(sourceFile, baseDirectory),
                new LinePositionSpan(position, position)));
        }
        return node;
    }

    public static string Explain(
        VerifyEntry entry, VerificationResult result, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(result);

        if (result.State == VerificationState.Verified) return string.Empty;
        if (result.State == VerificationState.Unverified) return result.Message ?? string.Empty;

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{SourceFileLocator.Resolve(entry.SourceFile, baseDirectory)}({entry.Line},{entry.Column})");
        if (!string.IsNullOrWhiteSpace(entry.Block))
            text.Append(CultureInfo.InvariantCulture, $": verify \"{entry.Block}\"");
        text.AppendLine();

        if (result.Expected is not null)
            text.AppendLine(CultureInfo.InvariantCulture, $"expected: {result.Expected}");
        if (result.Actual is not null)
            text.AppendLine(CultureInfo.InvariantCulture, $"actual:   {result.Actual}");
        if (!string.IsNullOrEmpty(result.Message))
            text.AppendLine(result.Message);

        AppendTrace(text, result.Trace);
        return text.ToString().TrimEnd();
    }

    private static void AppendTrace(StringBuilder text, ExecutionTrace? trace)
    {
        if (trace is null || trace.IsEmpty) return;
        text.AppendLine("trace:");
        foreach (var binding in trace.Bindings)
            text.AppendLine(CultureInfo.InvariantCulture, $"  {binding.Name} = {binding.RenderedValue}");
        foreach (var branch in trace.Branches)
            text.AppendLine(CultureInfo.InvariantCulture, $"  branch {branch.BranchId} took outcome {branch.OutcomeId}");
    }

    private static int? CaseIndex(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var marker = name.LastIndexOf(CaseMarker, StringComparison.Ordinal);
        if (marker < 0) return null;

        var digits = name[(marker + CaseMarker.Length)..];
        return digits.Length > 0
            && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : null;
    }
}
