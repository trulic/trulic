using System;
using System.Globalization;
using System.Text;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Verification;
using Trulic.Verification;
using PolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Testing.Internal;

/// <summary>
/// Builds the platform's <see cref="TestNode"/> for every row Trulic reports:
/// the executed <c>verify</c> assertions, the claims the manifest cannot
/// discharge, and the manifests discovery could not read.
/// </summary>
internal static class VerificationNodes
{
    private const string CaseMarker = "_Case";

    /// <summary>
    /// The namespace a row falls back to when it names no module of its own.
    /// </summary>
    private const string FrameworkNamespace = "Trulic.Testing";

    private const string UntargetedType = "Untargeted";
    private const string DiscoveryType = "Discovery";

    /// <summary>
    /// The stable identity of a row. <c>TargetFunction</c> is
    /// module-qualified, so it separates same-named rows of two modules. The
    /// Logic Hash is never folded in: it changes on every logic edit, which
    /// would orphan the row's history (ADR-0025).
    /// </summary>
    public static string Uid(string targetFunction, string name) =>
        string.IsNullOrEmpty(targetFunction) ? name : $"{targetFunction}:{name}";

    /// <summary>
    /// The label the tree shows: the verify block's title, plus the case index
    /// when the block holds more than one assertion, so the tree reads like the
    /// specification.
    /// </summary>
    public static string DisplayName(string block, string name)
    {
        var title = string.IsNullOrWhiteSpace(block) ? name : block;
        var index = CaseIndex(name);
        return index is null
            ? title
            : string.Format(CultureInfo.InvariantCulture, "{0} (case {1})", title, index.Value);
    }

    /// <summary>
    /// The platform state for a four-state outcome. The mapping itself is the
    /// verified <c>TestNodeOutcome</c> of <c>VerificationPolicy.trulic</c>;
    /// this method only turns the policy's word into the platform's type.
    /// </summary>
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

    /// <summary>A row the platform has found but not yet run.</summary>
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

    /// <summary>A row the executor has run.</summary>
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

    /// <summary>
    /// A <c>proof</c> or <c>conjecture</c> claim. The manifest carries no
    /// delegate for it, so the row is skipped and says which command does
    /// discharge it (ADR-0024).
    /// </summary>
    public static TestNode Undischarged(ClaimDescriptor descriptor, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var node = Locate(
            descriptor.TargetFunction, descriptor.Name,
            DisplayName(descriptor.Block, descriptor.Name),
            descriptor.SourceFile, descriptor.Line, descriptor.Column, baseDirectory);
        node.Properties.Add(new SkippedTestNodeStateProperty(string.Format(
            CultureInfo.InvariantCulture,
            "This {0} claim needs the solver, which the manifest does not carry. "
            + "Run `trulic compile verify` to discharge it.",
            descriptor.Kind == ClaimKind.Conjecture ? "conjecture" : "proof")));
        return node;
    }

    /// <summary>
    /// A manifest discovery could not read. Reporting it keeps a row that went
    /// missing visible instead of absent (ADR-0025). It belongs to no module
    /// and to no declaration, so it groups under the framework's own discovery
    /// step.
    /// </summary>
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

    /// <summary>
    /// The two levels Test Explorer draws above a row: the module of
    /// <paramref name="targetFunction"/> becomes the namespace and its
    /// declaration becomes the type. The last dot separates them, because a
    /// module name can hold dots and a declaration name cannot. A row that
    /// names no module takes the framework's namespace, and one that names no
    /// declaration takes <c>Untargeted</c> — the IDE invents a placeholder
    /// level for an empty one of either.
    /// </summary>
    private static TestMethodIdentifierProperty MethodIdentifier(
        string targetFunction, string name)
    {
        var dot = targetFunction.LastIndexOf('.');
        var module = dot > 0 ? targetFunction[..dot] : string.Empty;
        var declaration = dot >= 0 ? targetFunction[(dot + 1)..] : targetFunction;

        return Identify(
            module.Length == 0 ? FrameworkNamespace : module,
            declaration.Length == 0 ? UntargetedType : declaration,
            name);
    }

    /// <summary>
    /// The method half of the identity. <paramref name="methodName"/> is the
    /// manifest's stable row identifier, not the block's prose title, because
    /// the platform renders it where a method name goes. The assembly and the
    /// return type stay empty: a Trulic row has no CLR method behind it, and
    /// the platform sends neither field to the IDE. The parameter array stays
    /// empty so the rendered method reads as a bare identifier.
    /// </summary>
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
            // 1-based, passed through unchanged. A Visual Studio Test Explorer
            // run confirmed the base: "Go to Test" opens the row's own line.
            // No automated gate re-takes this: the dogfood gate compares two
            // sides that read the same manifest.
            var position = new LinePosition(line, column);
            node.Properties.Add(new TestFileLocationProperty(
                SourceFileLocator.Resolve(sourceFile, baseDirectory),
                new LinePositionSpan(position, position)));
        }
        return node;
    }

    /// <summary>
    /// Why a row is not verified, as text. A synthesized exception would carry
    /// a C# stack that points away from the <c>.trulic</c> file, so the detail
    /// is rendered instead (ADR-0025). An <c>Unverified</c> row already holds a
    /// real stack, and it is passed through as it stands.
    /// </summary>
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

    /// <summary>
    /// The 1-based case index the manifest's entry name carries when a verify
    /// block holds more than one assertion (<c>VerifyEntryNaming.EntryName</c>).
    /// </summary>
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
