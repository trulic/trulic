using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

/// <summary>Redacts diagnostic text before it enters generated documentation so values bound to
/// <c>@Secret</c> or any tag with <c>redacts</c> never appear in failed-build pages or <c>docs.json</c>.</summary>
public sealed class DocDiagnosticRedaction
{
    private readonly HashSet<string> _implementations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _implementationModules = new(StringComparer.Ordinal);
    private readonly HashSet<(string Module, SourceLocation At)> _protectedRejections = [];
    private readonly DocRedaction? _redaction;
    private readonly DocTaggedFields? _taggedFields;
    private readonly Lazy<string[]>? _allPrintedPatterns;
    private readonly Dictionary<string, List<ProtectedDecl>> _protectedByModule = new(StringComparer.Ordinal);
    private readonly HashSet<(string Module, SourceLocation At)> _protectedRows = [];

    /// <summary>The claims with a protected row. A counterexample gives the inputs of the row that fails.</summary>
    private readonly HashSet<(string Module, SourceLocation At)> _protectedCounterexamples = [];
    private readonly Lazy<ILookup<string, HiddenPart>>? _hiddenParts;

    private sealed record HiddenPart(SourceLocation Start, SourceLocation End, HashSet<string> Literals);

    private sealed record ProtectedDecl(string Name, SourceLocation Start, SourceLocation? End, bool GeneratedOnly);

    public DocDiagnosticRedaction(IReadOnlyList<ParsedModule> modules)
        : this(modules is { Count: > 0 } ? HirBinder.Bind(modules) : Array.Empty<BoundModule>()) { }

    internal bool CanShare => _redaction is { Results.IsEmpty: true };

    internal static DocDiagnosticRedaction ForBoundModules(IReadOnlyList<BoundModule> modules) =>
        modules.Count > 0 && modules[0].Analysis.OwnerSet is { } owner && owner.MatchesExactModules(modules)
            ? owner.GetOrAddDocDiagnosticRedaction(() => new DocDiagnosticRedaction(modules))
            : new DocDiagnosticRedaction(modules);

    private DocDiagnosticRedaction(IReadOnlyList<BoundModule> bound)
    {
        if (bound.Count == 0) return;
        var redaction = _redaction = DocRedaction.ForBoundModules(bound);
        _implementations = redaction.Implementations;
        _taggedFields = redaction.Fields;
        _allPrintedPatterns = new(() => _taggedFields.AllPrintedPatterns(bound));
        _hiddenParts = new(() => bound.SelectMany(module => module.Declarations
            .SelectMany(declaration => redaction.HiddenInRule(module, declaration) ?? [])
            .Select(node => (module.Name, Part: new HiddenPart(
                node.Tree.GetLocation(node.Span.Start), node.Tree.GetLocation(node.Span.End), Literals(node)))))
            .ToLookup(part => part.Name, part => part.Part, StringComparer.Ordinal));
        foreach (var module in bound)
        {
            if (redaction.HasProtectedImplementation(module))
                _implementationModules.Add(module.Name);
            var list = new List<ProtectedDecl>();
            var flows = redaction.Results.IsEmpty ? null : redaction.Results.FlowOf(module, []);
            foreach (var declaration in module.Declarations)
            {
                if (redaction.ProtectsFlows)
                    foreach (var flow in declaration.VerificationRows().Where(row => row.GivenCount.HasValue))
                        _protectedRows.Add((module.Name, flow.Location));
                var values = redaction.ProtectsEvidence(module, declaration);
                if (values || redaction.ProtectsGeneratedInputs(module, declaration))
                    list.Add(new ProtectedDecl(declaration.Name, declaration.Location, declaration.End, GeneratedOnly: !values));
                if (!values && flows is not null)
                    foreach (var row in declaration.VerificationRows())
                    {
                        var query = row.ObservationIn(module);
                        if (redaction.Results.ProtectsReceiver(row) || query is not null && redaction.ProtectsEvidence(module, query))
                            _protectedRows.Add((module.Name, row.Location));
                        var hidden = redaction.Results.HiddenPayload(query ?? declaration as BoundFunctionDecl, row, PayloadKind.Rejection);
                        if (hidden is not null)
                            _protectedRejections.Add((module.Name, row.Location));
                        if (redaction.Fields.HasHiddenResult(row)
                            || DocRowDisclosure.AddPayloadRedactions(row.Expectation, null, hidden, module.Analysis, null) is { Count: > 0 }
                            || row.Inputs.Any(input => flows(input.Value is BoundFieldInit named ? named.Value : input.Value))
                            || redaction.Results.AnyRead(module, row.Expectation, node => node is BoundExpr read && flows(read)))
                            _protectedRows.Add((module.Name, row.Location));
                    }
                if (!values)
                    foreach (var claim in declaration.Claims)
                    {
                        if (redaction.HidesFilter(module, declaration, claim))
                            _protectedRows.UnionWith(claim.Rows.Select(row => row.Location).Append(claim.Location).Select(at => (module.Name, at)));
                        else if (claim.Rows.Any(row => _protectedRows.Contains((module.Name, row.Location))))
                            _protectedCounterexamples.Add((module.Name, claim.Location));
                    }
            }
            if (list.Count > 0)
                _protectedByModule[module.Name] = list;
        }
    }

    /// <inheritdoc cref="DocRedaction.HiddenInRule"/>
    internal HashSet<SyntaxNode>? HiddenInRule(BoundModule module, BoundDecl declaration) => _redaction?.HiddenInRule(module, declaration);

    internal bool ProtectsImplementation(string target) => _implementations.Contains(target);

    internal string Entry(string target, string entry, int line, int column) =>
        ProtectsImplementation(target) ? $"{target} ({line},{column})" : entry;

    internal bool ProtectsResult(string? module, SourceLocation at, string? message, string? actual, string? expected,
        bool rejected = false, bool generated = false) =>
        (module is not null && (_protectedRows.Contains((module, at)) || _protectedCounterexamples.Contains((module, at))
            || rejected && _protectedRejections.Contains((module, at))))
        || (module is not null && ProtectsEvidenceAt(module, at, generated))
        || RendersProtected(message) || RendersProtected(actual) || RendersProtected(expected);

    internal string PrintedTagKey => string.Join("\n", (_taggedFields?.PrintedPatterns ?? []).OrderBy(p => p, StringComparer.Ordinal));

    internal bool RendersProtected(string? text) => text is not null && _taggedFields?.Renders(text) == true;

    // A filtered check can revisit a sibling's matching field or variant without retaining its value.
    internal string[] MatchingPatterns(string? message, string? actual, string? expected) =>
        [.. (_allPrintedPatterns?.Value ?? []).Where(pattern =>
            message?.Contains(pattern, StringComparison.Ordinal) == true
            || actual?.Contains(pattern, StringComparison.Ordinal) == true
            || expected?.Contains(pattern, StringComparison.Ordinal) == true)];

    internal bool ProtectsEvidenceAt(string module, SourceLocation at, bool generated) =>
        _protectedByModule.TryGetValue(module, out var declarations)
        && declarations.Any(decl => (generated || !decl.GeneratedOnly) && Contains(decl.Start, decl.End, at));

    /// <summary>Whether the text of a file that does not parse can state a protected value. No analysis tells which of its
    /// values a tag protects.</summary>
    internal static bool HoldsTag(SyntaxTree? unparsed) =>
        unparsed is null || unparsed.Root.DescendantTokens().Any(token => token.Kind == TokenKind.At);

    /// <summary>The diagnostic without its text, for a file that <see cref="HoldsTag"/>.</summary>
    internal static DocBuildDiagnostic Withhold(DocBuildDiagnostic diagnostic) =>
        diagnostic with { Message = DocRedaction.Placeholder, Help = null };

    public DocBuildDiagnostic ToDocDiagnostic(
        Diagnostic diagnostic,
        string? moduleName,
        string? relativeFile)
    {
        var severity = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => DocDiagnosticSeverity.Error,
            DiagnosticSeverity.Warning => DocDiagnosticSeverity.Warning,
            _ => DocDiagnosticSeverity.Info,
        };
        if (diagnostic.RestrictedDecision)
            return new DocBuildDiagnostic(diagnostic.Code, severity, "Restricted decision", null, null, null, null, null);
        var line = diagnostic.Location.Line > 0 ? diagnostic.Location.Line : (int?)null;
        var column = diagnostic.Location.Column > 0 ? diagnostic.Location.Column : (int?)null;
        var file = relativeFile?.Replace('\\', '/');

        var redactMessage = ShouldRedact(diagnostic, diagnostic.Message, moduleName);
        var message = redactMessage ? DocRedaction.Placeholder : diagnostic.Message;
        var help = diagnostic.Help is null ? null
            : (redactMessage || ShouldRedact(diagnostic, diagnostic.Help, moduleName)) ? null
            : diagnostic.Help;

        return new DocBuildDiagnostic(
            diagnostic.Code,
            severity,
            message,
            moduleName,
            file,
            line,
            column,
            help);
    }

    private bool ShouldRedact(Diagnostic diagnostic, string text, string? moduleName)
    {
        if (_taggedFields is not null && _taggedFields.Renders(text))
            return true;

        if (moduleName is null ? _implementationModules.Count > 0 : _implementationModules.Contains(moduleName))
            return true;
        if (moduleName is not null && _hiddenParts?.Value[moduleName].Any(part =>
                Contains(part.Start, part.End, diagnostic.Location) && part.Literals.Overlaps(QuotedLiterals(text))) == true)
            return true;
        if (!CarriesValueText(diagnostic.Code))
            return false;

        if (moduleName is not null && _protectedRows.Contains((moduleName, diagnostic.Location)))
            return true;

        if (moduleName is null || !_protectedByModule.TryGetValue(moduleName, out var protectedDecls))
            return false;

        foreach (var decl in protectedDecls)
        {
            if (decl.GeneratedOnly && diagnostic.Code == DiagnosticCodes.UntakenOutcome) continue;
            if (Contains(decl.Start, decl.End, diagnostic.Location))
                return true;
            if (text.StartsWith(decl.Name + ":", StringComparison.Ordinal)
                || text.StartsWith("`" + decl.Name + "_", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static HashSet<string> Literals(SyntaxNode node) =>
        [.. node.DescendantTokens().Where(token => IsLiteral(token.Kind)).Select(token => token.Value)];

    /// <summary>The literals of the source that <paramref name="text"/> quotes between backticks.</summary>
    private static IEnumerable<string> QuotedLiterals(string text) =>
        text.Split('`').Where((_, at) => at % 2 == 1).SelectMany(quote => Lexer.Tokenize(quote).Tokens)
            .Where(token => IsLiteral(token.Kind)).Select(token => token.Value);

    private static bool IsLiteral(TokenKind kind) =>
        kind is TokenKind.StringLiteral or TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral;

    private static bool CarriesValueText(string code) =>
        code is DiagnosticCodes.UntakenOutcome
            or DiagnosticCodes.VerifyFailed
            or DiagnosticCodes.IndistinguishableMutationVariant
            or DiagnosticCodes.UnprovenLanding
            or DiagnosticCodes.SureLandingFailure
            or DiagnosticCodes.LandingSoundnessAlarm
            or DiagnosticCodes.ProofUndischarged
            or DiagnosticCodes.ToolchainDisagreement
            or DiagnosticCodes.EmptyClaimDomain
            or DiagnosticCodes.ConfirmedDefect
            or DiagnosticCodes.IncompleteDecision
            or DiagnosticCodes.DecisionApprovalLost;

    private static bool Contains(SourceLocation start, SourceLocation? end, SourceLocation point)
    {
        if (point.Line <= 0)
            return false;
        if (point.Line < start.Line || (point.Line == start.Line && point.Column < start.Column))
            return false;
        if (end is not { Line: > 0 } stop)
            return point.Line == start.Line;
        return point.Line < stop.Line || (point.Line == stop.Line && point.Column <= stop.Column);
    }
}
