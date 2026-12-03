using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The pass-through half of the crossing.
/// <para>
/// A half-reached row is either a defect an issue owns (the baseline) or a
/// PASS-THROUGH (<c>CoLoweredKinds/pass-through-exemptions.txt</c>): the
/// analyzer's rule has nothing to judge in the member it does not classify, and
/// it reaches that member's children through the shared traversal. The crossing
/// cannot tell the two apart, because it reads type tests and not rules. So
/// a traversal exemption is re-taken here as a program: an expression the analyzer
/// flags, written inside the member it does not classify. Scoped rule subjects
/// instead use <see cref="RejectionApplicabilityJudgments_CoverTheNonContainerOwners"/>.
/// The traversal cell fails when
/// the walk stops passing through, and
/// <see cref="EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt"/>
/// fails when an exemption goes stale.
/// </para>
/// <para>
/// The unhandled members are DERIVED from the IL crossing, not read from the
/// file, so an exemption cannot name the wrong member. A member with children
/// takes a generic container around the analyzer's violation. A leaf member
/// (<c>IdentifierExpr</c>) cannot hold one, and a container cannot hold the
/// binary spelling of a capability read or of a pattern binder, so those cells
/// are written out one by one in <see cref="ExplicitCells"/>.
/// </para>
/// </summary>
public partial class CoLoweredKindConvergenceTests
{
    private const string Prelude = """
        module Gate

        union Color {
          Red
          Green
        }

        union Other {
          Blue
        }

        trait Auditable {
          Recorded: Integer
        }

        shape Point {
          X: Integer
        }

        union Box {
          Empty
          Holds(Value: Integer)
        }

        error E {
          Bad(Code: Integer)
        }

        """;

    /// <summary>
    /// One analyzer's violation, written in a function where a container can
    /// hold it. <c>{V}</c> is the violation after the container wraps it;
    /// <c>{flag}</c> is the Boolean a container branches on. A code reported at
    /// a location the walk does not visit names the violation's node kind as
    /// <c>Marker</c>, and the containment is read from it.
    /// </summary>
    private sealed record Harness(
        string Code, string Function, string Violation, string Clean, string Flag = "flag", string? Marker = null);

    private static readonly Dictionary<string, Harness> Harnesses =
        new Dictionary<string, Harness>(StringComparer.Ordinal)
        {
            ["BuiltInConstructorAnalyzer"] = new(
                DiagnosticCodes.InvalidBuiltInConstructor,
                "pure F(flag: Boolean, c: Color): Integer {\n  let probe = {V};\n  return 1;\n}",
                "Zone.Named(\"UTC\")", "Zone.Utc"),
            ["BytesConstructorAnalyzer"] = new(
                DiagnosticCodes.InvalidBytesLiteral,
                "pure F(flag: Boolean, c: Color): Integer {\n  let probe = {V};\n  return 1;\n}",
                "Bytes.FromHex(\"abc\")", "Bytes.FromHex(\"ab\")"),
            ["BytesReceiverAnalyzer"] = new(
                DiagnosticCodes.BytesMemberReceiver,
                "pure F(flag: Boolean, b: Bytes): Integer {\n  let probe = {V};\n  return 1;\n}",
                "b.map(x => x)", "b.take(1)"),
            ["ImplicitRenderingAnalyzer"] = new(
                DiagnosticCodes.ImplicitRendering,
                "pure F(flag: Boolean): Integer {\n  let probe = {V};\n  return 1;\n}",
                "\"n=\" + 1", "\"n=\" + \"1\""),
            ["IntrinsicReceiverAnalyzer"] = new(
                DiagnosticCodes.IntrinsicMemberReceiver,
                "pure F(flag: Boolean, n: Integer): Integer {\n  let probe = {V};\n  return 1;\n}",
                "n.Text.Head", "n.Text.Length"),
            ["ScalarLiteralSpellingAnalyzer"] = new(
                DiagnosticCodes.ScalarLiteralNamesNoValue,
                "pure F(flag: Boolean): Integer {\n  let probe = {V};\n  return 1;\n}",
                "Uuid(\"bad\")", "Uuid(\"123e4567-e89b-12d3-a456-426614174000\")"),
            ["TemporalArithmeticAnalyzer"] = new(
                DiagnosticCodes.UndefinedTemporalArithmetic,
                "pure F(flag: Boolean, at: Instant, span: Duration): Integer {\n  let probe = {V};\n  return 1;\n}",
                "at + at", "at + span"),
            ["TemporalMemberAnalyzer"] = new(
                DiagnosticCodes.TemporalMemberArity,
                "pure F(flag: Boolean, at: Instant): Integer {\n  let probe = {V};\n  return 1;\n}",
                "at.in()", "at.in(Zone.Utc)"),
            ["ExpressionPositionMatchAnalyzer"] = new(
                DiagnosticCodes.NonExpressionMatchArm,
                "pure F(flag: Boolean, c: Color): Integer {\n  let probe = {V};\n  return 1;\n}",
                "match c { Color.Red => { return 1; }, _ => 2 }", "match c { Color.Red => 1, _ => 2 }"),
            ["GuardCapabilityAnalyzer"] = new(
                DiagnosticCodes.GuardCapabilityAccess,
                "contextual F(flag: Boolean, c: Color): Integer\n  using [Moment]\n{\n  let probe = {V};\n  return 1;\n}",
                "match c { Color.Red when Moment > Moment => 1, _ => 2 }",
                "match c { Color.Red when flag => 1, _ => 2 }"),
            ["IntegerRangeAnalyzer"] = new(
                DiagnosticCodes.IntegerCheckOutOfRange,
                "pure F(flag: Boolean, n: Integer): Integer {\n  let probe = {V};\n  return 1;\n}",
                "n > 99999999999999999999999999", "n > 0"),
            ["OrderabilityAnalyzer"] = new(
                DiagnosticCodes.NonScalarRelationalOperand,
                "pure F(flag: Boolean, c: Color, p: Point): Integer {\n  let probe = {V};\n  return 1;\n}",
                "p < p", "p.X < p.X"),
            ["ScalarEqualityAnalyzer"] = new(
                DiagnosticCodes.MismatchedScalarEquality,
                "pure F(flag: Boolean, xs: List<Integer>): Integer {\n  let probe = {V};\n  return 1;\n}",
                "xs == 1", "xs == xs"),
            ["ScalarArithmeticAnalyzer"] = new(
                DiagnosticCodes.UndefinedScalarArithmetic,
                "pure F(flag: Boolean, c: Color): Integer {\n  let probe = {V};\n  return 1;\n}",
                "flag + 1", "1 + 1"),
            [nameof(TableRowWidthAnalyzer)] = new(
                DiagnosticCodes.TableRowWidthMismatch,
                "pure F(flag: Boolean): Integer {\n  let probe = {V};\n  return 1;\n}",
                "table (flag) { () => 1 }", "table (flag) { (_) => 1 }",
                Marker: nameof(TableExpr)),
            // A PascalCase lambda parameter (#1241 D16); the rule reads it at
            // the lambda.
            ["ValueNameCaseAnalyzer"] = new(
                DiagnosticCodes.PascalCaseValueName,
                "pure F(flag: Boolean, c: Color): Integer {\n  let probe = {V};\n  return 1;\n}",
                "[1].map(Item => Item + 1).Length", "[1].map(item => item + 1).Length"),
            ["TraitEqualityAnalyzer"] = new(
                DiagnosticCodes.TraitOperandEquality,
                "pure F(flag: Boolean, c: Color, a: Auditable): Integer {\n  let probe = {V};\n  return 1;\n}",
                "a == a", "a.Recorded == a.Recorded"),
        };

    /// <summary>
    /// A node kind that can hold an expression, and the spelling that puts the
    /// violation inside it. The parse in <see cref="AssertFlaggedInside"/>
    /// checks that the spelling really yields that kind around the flagged node.
    /// </summary>
    private static readonly Dictionary<string, string> Containers =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Every match-arm body parses as an ExprStatement around its expression.
            ["ExprStatement"] = "match {flag} { _ => {V} }",
            ["MatchExpr"] = "match {flag} { _ => {V} }",
            ["ReturnStatement"] = "{V}",
            ["RejectStatement"] = "{V}",
            ["IfExpr"] = "if ({flag}) { {V} } else { {V} }",
            ["TableExpr"] = "table ({flag}) { (true) => {V}, (_) => {V} }",
            ["ListExpr"] = "[{V}]",
            ["MemberAccessExpr"] = "[{V}].Length",
        };

    /// <summary>
    /// The cells no container can write: the unhandled member is a leaf, or it
    /// is the spelling of the read itself.
    /// </summary>
    private static readonly Dictionary<(string Analyzer, string Kind), (string Code, string Source)>
        ExplicitCells = new Dictionary<(string, string), (string, string)>
        {
            // The capability read is the head under the comparison; the
            // binder's walk reaches it there.
            [("GuardCapabilityAnalyzer", "BinaryExpr")] = (
                DiagnosticCodes.GuardCapabilityAccess,
                "contextual F(c: Color, z: Zone): Integer\n  using [Moment]\n{\n  return match c {\n    Color.Red when Moment.in(z) == Moment.in(z) => 1\n    _ => 2\n  };\n}"),
            // A dotted name binds nothing; the value name whose lambda holds
            // one is still a site (#1241 D16).
            [("ValueNameCaseAnalyzer", "QualifiedIdentifierExpr")] = (
                DiagnosticCodes.PascalCaseValueName,
                "pure F(c: Color): Integer {\n  return [c].filter(Item => Item == Color.Red).Length;\n}"),
            // Not a diagnostic: the binder names LSP rename refuses over. A
            // pattern binder under a comparison is still one of them.
            [("EntityIdentityAnalyzer", "BinaryExpr")] = (
                "binder",
                "entity Product {\n  ProductId: Uuid\n  Content: Box\n  check (match Content { Box.Holds(productId) => true, _ => false }) == true\n    rejects E.Bad(1)\n}"),
            [("VerifyRowLabelAnalyzer", "BinaryExpr")] = (
                DiagnosticCodes.ExtraPositionalRowInput,
                "pure F(): Integer\n  verify \"extra expression\" { (1 + 2) == 0 }\n{ return 0; }"),
        };

    private static Dictionary<string, string> ReadExemptions()
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(ExemptionsPath)) return rows;
        foreach (var line in File.ReadAllLines(ExemptionsPath))
        {
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            var parts = text.Split(" | ");
            Assert.True(parts.Length == 4 && parts[3].Trim().Length > 0,
                $"An exemption row is `analyzer | dispatch method | class | reason`: {text}");
            rows[string.Join(" | ", parts[..3])] = parts[3];
        }
        return rows;
    }

    /// <summary>
    /// Every pass-through exemption, re-taken as a program over each member it
    /// does not classify. The unhandled members come from the crossing, so the
    /// table of cells cannot drift from the file without failing here.
    /// </summary>
    [Fact]
    public void EveryPassThroughExemption_StillReachesTheUnhandledSibling()
    {
        var exempt = ReadExemptions();
        Assert.NotEmpty(exempt);
        var found = HalfReached();

        var used = new HashSet<(string, string)>();
        var failures = new List<string>();
        foreach (var row in exempt.Keys.OrderBy(r => r, StringComparer.Ordinal))
        {
            // A stale row is the crossing's failure, not this one's.
            if (!found.TryGetValue(row, out var reaches)) continue;
            var parts = row.Split(" | ");
            var analyzer = parts[0];
            var reached = reaches.Split(' ');
            foreach (var kind in parts[2].Split(' ').Where(k => !reached.Contains(k)))
            {
                used.Add((analyzer, kind));
                var failure = RunCell(analyzer, kind);
                if (failure is not null) failures.Add($"{row} — {kind}: {failure}");
            }
        }

        var unusedExplicit = ExplicitCells.Keys.Where(cell => !used.Contains(cell)).ToList();
        Assert.True(failures.Count == 0 && unusedExplicit.Count == 0,
            "A pass-through exemption no longer passes through, or has no cell:\n  "
            + string.Join("\n  ", failures)
            + (unusedExplicit.Count == 0 ? "" : "\nExplicit cells no exemption needs: "
                + string.Join(", ", unusedExplicit)));
    }

    private static string? RunCell(string analyzer, string kind)
    {
        if (kind == "RejectStatement" && ScopedRejectionOwners.Contains(analyzer))
            return AssertScopedRejectionOwner(analyzer);
        if (ExplicitCells.TryGetValue((analyzer, kind), out var cell))
            return AssertFlaggedInside(Prelude + cell.Source, cell.Code, kind);

        if (!Harnesses.TryGetValue(analyzer, out var harness))
            return "no harness: add the analyzer's violation to Harnesses, or an explicit cell";
        if (!Containers.TryGetValue(kind, out var container))
            return "no container for this kind: add one, or an explicit cell";

        string Program(string violation)
        {
            var function = kind == "RejectStatement"
                ? harness.Function.Replace("let probe = {V};", "reject {V};", StringComparison.Ordinal)
                : kind == "ReturnStatement"
                ? harness.Function.Replace(
                    "let probe = {V};\n  return 1;",
                    "return {V};",
                    StringComparison.Ordinal)
                : harness.Function;
            return Prelude + function.Replace("{V}",
                container.Replace("{flag}", harness.Flag).Replace("{V}", violation), StringComparison.Ordinal);
        }

        // The clean twin must stay silent, or the cell cannot tell a nested
        // violation from a harness that fires on anything.
        var clean = Codes(Program(harness.Clean));
        if (clean.Contains(harness.Code))
            return $"the clean twin also reports {harness.Code}";
        if (harness.Marker is { } marker)
        {
            // The violation's node must sit under the member and produce the diagnostic.
            var source = Program(harness.Violation);
            if (!Codes(source).Contains(harness.Code)) return $"{harness.Code} is not reported";
            var holds = Roots(TrulicParser.Parse(source)).SelectMany(Descendants)
                .Where(node => node.GetType().Name == kind)
                .Any(node => Descendants(node).Skip(1).Any(d => d.GetType().Name == marker));
            return holds ? null : $"no {marker} sits under a {kind}";
        }
        return AssertFlaggedInside(Program(harness.Violation), harness.Code, kind);
    }

    private static readonly HashSet<string> ScopedRejectionOwners = new(StringComparer.Ordinal)
    {
        nameof(BoundaryParserTypeAnalyzer), nameof(ComparisonOperatorAnalyzer),
        nameof(EntityIdentityAnalyzer), nameof(GenericCheckVisibilityAnalyzer),
    };

    [Fact]
    public void RejectionApplicabilityJudgments_CoverTheNonContainerOwners()
    {
        var owners = HalfReached().Where(row => row.Key.Split(" | ")[2] == "EmitStatement RejectStatement")
            .Where(row => !row.Value.Split(' ').Contains("RejectStatement"))
            .Select(row => row.Key.Split(" | ")[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(14, owners.Count);
        Assert.Equal(ScopedRejectionOwners.OrderBy(name => name),
            owners.Where(name => !Harnesses.ContainsKey(name)).OrderBy(name => name));
        Assert.All(ScopedRejectionOwners, owner => Assert.Null(AssertScopedRejectionOwner(owner)));
    }

    private static string? AssertScopedRejectionOwner(string owner)
    {
        var (bad, clean, negative, code) = owner switch
        {
            nameof(BoundaryParserTypeAnalyzer) => (
                "shape Page<T> { Items: List<T> } shape Bad { Items: Page<List<Integer>> }",
                "shape Page<T> { Items: List<T> } shape Bad { Items: Page<Integer> }",
                "shape Page<T> { Items: List<T> }", DiagnosticCodes.BoundaryParserUnsupportedType),
            nameof(ComparisonOperatorAnalyzer) => (
                "pure Compare(): Bytes verify \"row\" { () < Bytes.Empty } { return Bytes.Empty; }",
                "pure Compare(): Bytes verify \"row\" { () == Bytes.Empty } { return Bytes.Empty; }",
                "pure Compare(): Bytes { return Bytes.Empty; }", DiagnosticCodes.UndefinedScalarArithmetic),
            nameof(EntityIdentityAnalyzer) => (
                "entity Item { Value: Integer }", "entity Item { Id: Uuid\nValue: Integer }",
                "shape Item { Value: Integer }", DiagnosticCodes.EntityNoIdentityField),
            nameof(GenericCheckVisibilityAnalyzer) => (
                "shape Pair<T> { Left: T\nRight: T\ncheck Left < Right rejects E.Bad(1) }",
                "shape Pair<T> { Left: T\nRight: T\ncheck Left == Right rejects E.Bad(1) }",
                "shape Pair<T> { Left: T\nRight: T }", DiagnosticCodes.TypeParamCheckOperation),
            _ => throw new ArgumentOutOfRangeException(nameof(owner)),
        };
        // These rules govern declarations or claim rows, not function-body values.
        var outside = owner switch
        {
            nameof(BoundaryParserTypeAnalyzer) =>
                "\npure Outside(page: Page<List<Integer>>): Integer { reject page; return 1; }",
            nameof(ComparisonOperatorAnalyzer) =>
                "\npure Outside(): Integer { reject Bytes.Empty < Bytes.Empty; return 1; }",
            _ => "\npure Outside(n: Integer): Integer { reject n + 1; return n; }",
        };
        IReadOnlyList<Diagnostic> Analyze(string declaration)
        {
            var module = TrulicParser.Parse(Prelude + declaration + outside);
            Assert.Single(module.Declarations.OfType<FunctionDecl>().Where(fn => fn.Name == "Outside")
                .SelectMany(fn => Descendants(fn.Body!)).OfType<RejectStatement>());
            return owner switch
            {
                nameof(BoundaryParserTypeAnalyzer) => BoundaryParserTypeAnalyzer.Analyze([module])
                    .Select(diagnostic => diagnostic.Diagnostic).ToArray(),
                nameof(ComparisonOperatorAnalyzer) => ComparisonOperatorAnalyzer.Analyze(module, [module]),
                nameof(EntityIdentityAnalyzer) => EntityIdentityAnalyzer.Analyze(module, out _),
                nameof(GenericCheckVisibilityAnalyzer) => GenericCheckVisibilityAnalyzer.Analyze(module),
                _ => throw new ArgumentOutOfRangeException(nameof(owner)),
            };
        }
        var diagnostics = Analyze(bad);
        Assert.Equal(code, Assert.Single(diagnostics).Code);
        Assert.Empty(Analyze(clean));
        Assert.Empty(Analyze(negative));
        return null;
    }

    /// <summary>
    /// The complexity walk counts a decision under each member that adds none of
    /// its own: an arm-body or return wrapper and a member access.
    /// </summary>
    public static TheoryData<string> ComplexityPassThroughKinds() => new() { "ExprStatement", "MemberAccessExpr", "ReturnStatement" };

    [Theory]
    [MemberData(nameof(ComplexityPassThroughKinds))]
    public void ComplexityPassThrough_UsesConfiguredCeilingAndLinearControls(string kind)
    {
        AssertComplexityCell(ComplexityProgram(kind, "0"), kind, 1, 0);
        AssertComplexityCell(ComplexityProgram(kind, "if (flag) { 1 } else { 0 }"), kind, 2, 1);
    }

    [Theory]
    [MemberData(nameof(ComplexityPassThroughKinds))]
    public void ComplexityPassThrough_AssertionsDetectAnOmittedDecisionChild(string kind)
    {
        var source = ComplexityProgram(kind, "0");
        AssertComplexityCell(source, kind, 1, 0);
        Assert.Throws<Xunit.Sdk.EqualException>(() => AssertComplexityCell(source, kind, 2, 1));
    }

    private static string ComplexityProgram(string kind, string expression) =>
        Prelude + "private pure F(flag: Boolean): Integer { return {V}; }".Replace("{V}",
            Containers[kind].Replace("{flag}", "flag", StringComparison.Ordinal)
                .Replace("{V}", expression, StringComparison.Ordinal), StringComparison.Ordinal);

    private static void AssertComplexityCell(string source, string kind, int expectedCc, int expectedWarnings)
    {
        var module = TrulicParser.Parse(source);
        var config = TrulicProjectConfig.Empty with { Complexity = new ComplexityConfig(1) };
        var analysis = SemanticAnalyzer.Analyze([module], config);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var owner = Assert.Single(analysis.Modules.SelectMany(m => DocOutcomeOwners.Of(m, ModuleAnalysis.Build(m, analysis.Modules))));
        Assert.Equal(expectedCc, owner.Cc);
        Assert.Equal(("Gate.F", "function"), (owner.Target, owner.Kind));
        var warnings = analysis.Diagnostics.Where(diagnostic => diagnostic.Code == DiagnosticCodes.ComplexityCeilingExceeded).ToArray();
        Assert.Equal(expectedWarnings, warnings.Length);
        var line = Array.FindIndex(source.Split('\n'), text => text.StartsWith("private pure F", StringComparison.Ordinal)) + 1;
        Assert.All(warnings, warning => Assert.Equal((DiagnosticSeverity.Warning, new SourceLocation(line, 1),
                "Function 'Gate.F' has cyclomatic complexity 2, above the configured maximum of 1."),
            (warning.Severity, warning.Location, warning.Message)));
        var body = module.Declarations.OfType<FunctionDecl>().Single().Body!;
        Assert.Contains(Descendants(body), node => node.GetType().Name == kind);
        if (expectedWarnings > 0)
            Assert.Contains(Descendants(body).Where(node => node.GetType().Name == kind),
                parent => Descendants(parent).Skip(1).Any(node => node is IfExpr));
    }

    private static HashSet<string> Codes(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Select(d => d.Code).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The analyzer flags a node that has a node of <paramref name="kind"/>
    /// above it or below it — so the program really holds the member the
    /// exemption is about, around or under the flagged site.
    /// </summary>
    private static string? AssertFlaggedInside(string source, string code, string kind)
    {
        var module = TrulicParser.Parse(source);
        List<SourceLocation> flagged;
        if (code == "binder")
        {
            var names = EntityIdentityAnalyzer.CollectCheckAndTransitionBindingNames(
                module.Declarations.OfType<EntityDecl>().Single());
            flagged = Roots(module).SelectMany(Descendants).OfType<IdentifierExpr>()
                .Where(id => names.Contains(id.Name)).Select(id => id.Location).ToList();
        }
        else
        {
            flagged = SemanticAnalyzer.Analyze([module]).Diagnostics
                .Where(d => d.Code == code).Select(d => d.Location).ToList();
        }
        if (flagged.Count == 0) return $"{code} is not reported";

        var trees = Roots(module).Concat(module.Declarations.OfType<FunctionDecl>()
            .Where(function => function.Body is not null)
            .Select(function => (AstNode)function.Body!));
        foreach (var location in flagged)
            if (trees.Any(root => KindAroundOrUnder(root, location, kind)))
                return null;
        return $"{code} is reported, but not at a node with a {kind} around or under it";
    }

    private static bool KindAroundOrUnder(AstNode root, SourceLocation location, string kind)
    {
        bool Visit(AstNode node, bool kindAbove)
        {
            var isKind = node.GetType().Name == kind;
            if (node.Location == location
                && (kindAbove || isKind || Descendants(node).Any(d => d.GetType().Name == kind)))
                return true;
            foreach (var child in AstWalk.Children(node))
                if (Visit(child, kindAbove || isKind)) return true;
            return false;
        }
        return Visit(root, false);
    }

    private static IEnumerable<AstNode> Roots(ModuleDecl module) =>
        Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.Enumerate(module).Select(root => root.Node);

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
