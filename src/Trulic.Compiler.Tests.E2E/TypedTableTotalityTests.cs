using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The totality gate of the typing pass (#1241, option A of #1228): every
/// node of every corpus module that the table answers for has an entry. The
/// module is the one every analyzer reads, after name resolution has
/// qualified its names (<see cref="UfcsRewriter"/>). A
/// value has a type and a conversion, a name has a symbol, a binder and a
/// type annotation have a type. An entry may be <c>Error</c> only where an
/// error diagnostic lies at the node. The node population comes from an AST
/// walk over <see cref="ExpressionRootEnumerator"/>'s roots, not from the
/// typing pass, so the pass cannot define what the gate checks.
/// </summary>
public class TypedTableTotalityTests
{
    public static TheoryData<string> Programs()
    {
        var data = new TheoryData<string>();
        foreach (var name in TypingCorpus.Names())
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void EveryNode_HasAnEntry_OrAnErrorAtIt(string name)
    {
        var gaps = TotalityWalk.Gaps(TypingCorpus.Sources(name));
        Assert.True(gaps.Count == 0,
            $"'{name}' has {gaps.Count} node(s) the typed table does not answer for:\n"
            + string.Join("\n", gaps.Take(40).Select(g => "  " + g)));
    }

    /// <summary>
    /// The walk can go red: a table that drops one entry of each kind is
    /// reported once for each, at the node.
    /// </summary>
    [Fact]
    public void Walk_ReportsEachMissingEntryKind()
    {
        const string source = """
            module Test.Totality

            union Status {
              Pending
              Done
            }

            pure Pick(s: Status, xs: List<Integer>): Integer
              verify "picks" {
                (Status.Pending, [1, 2]) == 3
                (Status.Done, [1]) == 0
              }
            {
              let n: Integer = xs.sum(x => x);
              return match s {
                Pending => n
                Done => 0
              };
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == CompilerSeverity.Error);
        var module = result.Analyses!.Modules[0];
        var typed = result.Analyses.For(module).Typed;
        Assert.Empty(TotalityWalk.Gaps(module, typed, result.Diagnostics));

        var dropped = new TypedTableView(typed)
        {
            DropType = node => node is IdentifierExpr { Name: "n" },
            DropSymbol = node => node is IdentifierExpr { Name: "Pending" },
            DropConversion = node => node is LiteralExpr { RawValue: "0", Location.Line: 17 },
            DropLambdaParameter = _ => true,
            DropBinding = let => let.Name == "n",
        };
        var gaps = TotalityWalk.Gaps(module, dropped, result.Diagnostics)
            .Select(gap => gap.Kind).OrderBy(kind => kind, StringComparer.Ordinal).ToList();
        Assert.Equal(["binding", "conversion", "lambda-parameter", "symbol", "type"], gaps);
    }

    /// <summary>
    /// A hole the typing pass leaves silent, because it believes another
    /// rule refuses the value, is answered only by that rule's error at the
    /// node: the gate does not read the pass's own cascade flag (review R1).
    /// A foreign bare variant is such a hole, and TRULIC2099 is the error.
    /// </summary>
    [Fact]
    public void ASilentHole_IsAnsweredByAnotherRulesErrorAtIt_NotByThePassesFlag()
    {
        const string source = """
            module Test.Totality

            union Holder {
              Holds
              Empty
            }

            union Other {
              Kept
            }

            pure Pick(n: Integer): Holder {
              return Kept;
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var foreign = Assert.Single(result.Diagnostics, d => d.Code == "TRULIC2099");
        var module = result.Analyses!.Modules[0];
        var typed = result.Analyses.For(module).Typed;
        var kept = module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements
            .OfType<ReturnStatement>().Single().Value;
        Assert.True(typed.HoleAt(kept) is { Cascade: true }, "the pass leaves the hole silent");

        Assert.Empty(TotalityWalk.Gaps(module, typed, result.Diagnostics));
        var others = result.Diagnostics.Where(d => !ReferenceEquals(d, foreign)).ToList();
        var gap = Assert.Single(TotalityWalk.Gaps(module, typed, others));
        Assert.Equal(("type-error", 13), (gap.Kind, gap.Location.Line));
    }
}

/// <summary>A node the typed table does not answer for.</summary>
internal sealed record TotalityGap(string Kind, string Module, SourceLocation Location, string Node)
{
    public override string ToString() => $"{Kind} {Module} {Location.Line}:{Location.Column} {Node}";
}

/// <summary>The table, as the gate reads it, with a seam that drops entries
/// so the walk's own red case can be shown.</summary>
internal sealed class TypedTableView(TypedModule typed)
{
    public Func<AstNode, bool> DropType { get; init; } = _ => false;
    public Func<AstNode, bool> DropSymbol { get; init; } = _ => false;
    public Func<AstNode, bool> DropConversion { get; init; } = _ => false;
    public Func<LambdaExpr, bool> DropLambdaParameter { get; init; } = _ => false;
    public Func<LetStatement, bool> DropBinding { get; init; } = _ => false;

    public bool TryGetType(AstNode node, out BoundType? type)
    {
        type = null;
        return !DropType(node) && typed.TryGetType(node, out type);
    }

    public bool HasConversion(AstNode node) => !DropConversion(node) && typed.HasConversionEntry(node);

    public TypedModule.Hole? HoleAt(AstNode node) => typed.HoleAt(node);

    public bool HasSymbol(AstNode node) => !DropSymbol(node) && typed.SymbolOf(node) is not null;

    public Symbol? SymbolOf(AstNode node) => DropSymbol(node) ? null : typed.SymbolOf(node);

    public bool TryGetLambdaParameter(LambdaExpr lambda, out BoundType? type)
    {
        type = null;
        return !DropLambdaParameter(lambda) && typed.TryGetLambdaParameter(lambda, out type);
    }

    public bool TryGetBinding(LetStatement let, out BoundType? type)
    {
        type = null;
        return !DropBinding(let) && typed.TryGetType(let, out type);
    }
}

/// <summary>
/// The node population of the totality gate, by syntactic role. A value
/// needs a type and a conversion; a name in a value or a callee position
/// needs a symbol; a pattern name needs a symbol, and a type when it binds; a
/// literal pattern, a type annotation, a <c>let</c>, a lambda parameter and a
/// <c>forall</c> binding need a type.
/// </summary>
internal static class TotalityWalk
{
    public static IReadOnlyList<TotalityGap> Gaps(IReadOnlyList<(string Path, string Source)> sources)
    {
        var parsed = new List<ModuleDecl>();
        var parseDiagnostics = new List<CompilerDiagnostic>();
        foreach (var (_, source) in sources)
        {
            var (module, diagnostics) = TrulicParser.TryParse(source);
            parseDiagnostics.AddRange(diagnostics);
            if (module is not null) parsed.Add(module);
        }
        if (parseDiagnostics.Exists(d => d.Severity == CompilerSeverity.Error))
            return [];
        var result = SemanticAnalyzer.Analyze(parsed);
        var gaps = new List<TotalityGap>();
        var analyses = result.Analyses!;
        foreach (var module in analyses.Modules)
            gaps.AddRange(Gaps(module, analyses.For(module).Typed, result.Diagnostics));
        return gaps;
    }

    public static IReadOnlyList<TotalityGap> Gaps(
        ModuleDecl module, TypedModule typed, IReadOnlyList<CompilerDiagnostic> diagnostics) =>
        Gaps(module, new TypedTableView(typed), diagnostics);

    public static IReadOnlyList<TotalityGap> Gaps(
        ModuleDecl module, TypedTableView typed, IReadOnlyList<CompilerDiagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == CompilerSeverity.Error).ToList();
        var gaps = new List<TotalityGap>();
        var walker = new Walker(module.Name, typed, errors, gaps);
        var claimBinders = ClaimBinders(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            walker.Binders = claimBinders.TryGetValue(root.Node, out var binders) ? binders : null;
            walker.Visit(root.Node, Role.Value);
        }
        walker.Binders = null;
        foreach (var decl in module.Declarations.OfType<FunctionDecl>())
            foreach (var block in decl.ForallBlocks)
                foreach (var binding in block.Bindings)
                    walker.RequireType(binding, "forall-binding");
        return gaps;
    }

    /// <summary>The bindings of the <c>forall</c> block each of its roots
    /// (the <c>where</c> clause, a row's inputs and expectation) reads: a
    /// binding its uses cannot type is the hole, reported at the binding
    /// once (#1241, D12).</summary>
    private static Dictionary<AstNode, IReadOnlyList<ForallBinding>> ClaimBinders(ModuleDecl module)
    {
        var binders = new Dictionary<AstNode, IReadOnlyList<ForallBinding>>(ReferenceEqualityComparer.Instance);
        foreach (var block in module.Declarations.OfType<FunctionDecl>().SelectMany(function => function.ForallBlocks))
        {
            if (block.Where is not null) binders[block.Where] = block.Bindings;
            foreach (var assertion in block.Assertions)
            {
                foreach (var input in assertion.Inputs) binders[input] = block.Bindings;
                if (assertion.Expected.EqualityValue is { } value) binders[value] = block.Bindings;
            }
        }
        return binders;
    }

    private enum Role { Value, Callee, Pattern }

    private sealed class Walker(
        string module, TypedTableView typed, IReadOnlyList<CompilerDiagnostic> errors, List<TotalityGap> gaps)
    {
        /// <summary>The <c>forall</c> bindings the root reads, when it is a
        /// claim's row or <c>where</c> clause.</summary>
        public IReadOnlyList<ForallBinding>? Binders { get; set; }

        public void Visit(AstNode node, Role role)
        {
            switch (node)
            {
                case Block block:
                    foreach (var statement in block.Statements) Visit(statement, Role.Value);
                    if (block.TrailingExpr is not null) Visit(block.TrailingExpr, Role.Value);
                    return;
                case LetStatement let:
                    if (!typed.TryGetBinding(let, out var bindingType)) Gap("binding", let);
                    else if (bindingType is null && !ErrorAt(let)) Gap("binding-error", let);
                    if (let.TypeAnnotation is not null) RequireType(let.TypeAnnotation, "annotation");
                    Visit(let.Value, Role.Value);
                    return;
                case ExprStatement statement:
                    Visit(statement.Expression, Role.Value);
                    return;
                case FieldAssignment or IndexedFieldAssignment:
                    foreach (var child in AstWalk.Children(node)) Visit(child, Role.Value);
                    return;
                case ReturnStatement or RejectStatement or EmitStatement or IfStatement:
                    foreach (var child in AstWalk.Children(node)) Visit(child, Role.Value);
                    return;
            }

            if (role == Role.Pattern)
            {
                VisitPattern(node);
                return;
            }
            if (role == Role.Callee)
            {
                switch (node)
                {
                    case IdentifierExpr or QualifiedIdentifierExpr or ItExpr:
                        RequireSymbol(node);
                        return;
                    case MemberAccessExpr member:
                        Visit(member.Object, Role.Value);
                        return;
                }
            }

            RequireType(node, "type");
            if (!typed.HasConversion(node)) Gap("conversion", node);
            if (node is IdentifierExpr or QualifiedIdentifierExpr)
                RequireSymbol(node);

            switch (node)
            {
                case CallExpr call:
                    Visit(call.Target, Role.Callee);
                    foreach (var argument in call.Arguments) Visit(argument, Role.Value);
                    return;
                case MatchExpr match:
                    Visit(match.Subject, Role.Value);
                    foreach (var arm in match.Arms)
                    {
                        Visit(arm.Pattern, Role.Pattern);
                        if (arm.Guard is not null) Visit(arm.Guard, Role.Value);
                        Visit(arm.Body, Role.Value);
                    }
                    return;
                case TableExpr table:
                    foreach (var input in table.InputVars) Visit(input, Role.Value);
                    foreach (var row in table.Rows)
                    {
                        foreach (var pattern in row.Patterns) Visit(pattern, Role.Pattern);
                        Visit(row.Result, Role.Value);
                    }
                    return;
                case LambdaExpr lambda:
                    if (!typed.TryGetLambdaParameter(lambda, out var parameterType)) Gap("lambda-parameter", lambda);
                    else if (parameterType is null && !ErrorAt(lambda)) Gap("lambda-parameter-error", lambda);
                    Visit(lambda.Body, Role.Value);
                    return;
                case ConstructExpr construct:
                    RequireType(construct.Type, "annotation");
                    foreach (var assignment in construct.Assignments)
                    {
                        if (assignment.Key is not null) Visit(assignment.Key, Role.Value);
                        Visit(assignment.Value, Role.Value);
                    }
                    return;
                case WithExpr with:
                    Visit(with.Base, Role.Value);
                    foreach (var assignment in with.Assignments)
                        foreach (var child in AstWalk.Children(assignment))
                            Visit(child, Role.Value);
                    return;
                default:
                    foreach (var child in AstWalk.Children(node)) Visit(child, Role.Value);
                    return;
            }
        }

        private void VisitPattern(AstNode pattern)
        {
            switch (pattern)
            {
                case IdentifierExpr { Name: "_" }:
                    return;
                case IdentifierExpr or QualifiedIdentifierExpr:
                    var symbol = typed.SymbolOf(pattern);
                    if (symbol is null) RequireSymbol(pattern);
                    else if (symbol is Symbol.ArmBinder) RequireType(pattern, "type");
                    return;
                case LiteralExpr:
                    RequireType(pattern, "type");
                    return;
                case CallExpr call:
                    Visit(call.Target, Role.Callee);
                    foreach (var argument in call.Arguments) VisitPattern(argument);
                    return;
                case ConstructExpr construct:
                    foreach (var assignment in construct.Assignments) VisitPattern(assignment.Value);
                    return;
                case NoneExpr:
                    return;
                default:
                    foreach (var child in AstWalk.Children(pattern)) VisitPattern(child);
                    return;
            }
        }

        /// <summary>A name resolves, or an error lies at it.</summary>
        private void RequireSymbol(AstNode node)
        {
            if (!typed.HasSymbol(node) && !ErrorAt(node)) Gap("symbol", node);
        }

        public void RequireType(AstNode node, string kind)
        {
            if (!typed.TryGetType(node, out var type)) Gap(kind, node);
            else if (type is null && !ErrorAt(node)) Gap(kind + "-error", node);
        }

        /// <summary>An error lies at the node: within it, at a binding it
        /// reads, or within what the typing pass records as its hole's cause
        /// (the statement that holds it and the bindings it reads); or the
        /// node is a binding whose value has an error at it. An error
        /// elsewhere in the root does not answer for it (review N2), and
        /// neither does the pass's own cascade flag: a hole the pass leaves
        /// silent needs the other rule's error here (review R1).</summary>
        private bool ErrorAt(AstNode node) =>
            ErrorWithin(node)
            || node is IdentifierExpr { Name: var name } && Binders?.Any(binder => binder.Name == name && ErrorWithin(binder)) == true
            || typed.HoleAt(node) is { } hole && hole.Causes.Any(ErrorWithin)
            // A binding is untyped where its value is.
            || node is LetStatement { Value: var value } && ErrorAt(value);

        private bool ErrorWithin(AstNode node)
        {
            var end = node.End ?? node.Location;
            return errors.Any(error =>
                Compare(error.Location, node.Location) >= 0 && Compare(error.Location, end) <= 0);
        }

        private static int Compare(SourceLocation a, SourceLocation b) =>
            a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

        private void Gap(string kind, AstNode node)
        {
            var text = node.ToString();
            gaps.Add(new TotalityGap(kind, module, node.Location, text.Length > 140 ? text[..140] : text));
        }
    }
}

/// <summary>
/// The corpus of the totality gate: the examples, the stdlib, the dogfooded
/// modules of each project, each codegen snapshot, each probe, each refused
/// sample and each documentation block that is not ignored.
/// </summary>
internal static class TypingCorpus
{
    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<(string Path, string Source)>>> All =
        new(Build);

    public static IEnumerable<string> Names() => All.Value.Keys.OrderBy(k => k, StringComparer.Ordinal);

    public static IReadOnlyList<(string Path, string Source)> Sources(string name) => All.Value[name];

    private static Dictionary<string, IReadOnlyList<(string Path, string Source)>> Build()
    {
        var root = GoldenFile.RepoRoot();
        var programs = new Dictionary<string, IReadOnlyList<(string Path, string Source)>>(StringComparer.Ordinal);
        static bool Built(string f) =>
            f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

        void AddFiles(string name, IEnumerable<string> files) =>
            programs[name] = files.Where(f => !Built(f)).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))
                .ToList();

        AddFiles("examples", Directory.GetFiles(Path.Combine(root, "examples"), "*.trulic"));
        AddFiles("stdlib", Directory.GetFiles(Path.Combine(root, "stdlib"), "*.trulic"));
        foreach (var project in new[] { "Trulic.Compiler", "Trulic.Verification", "Trulic.Verification.Execution", "Trulic.Lsp", "Trulic.Cli" })
        {
            var files = Directory.GetFiles(Path.Combine(root, "src", project), "*.trulic", SearchOption.AllDirectories);
            if (files.Length > 0) AddFiles("dogfood:" + project, files);
        }
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots"), "*.trulic"))
            AddFiles("snapshot:" + Path.GetFileNameWithoutExtension(file), [file]);
        foreach (var dir in Directory.GetDirectories(Path.Combine(root, "src", "Trulic.Compiler.Tests.E2E", "probes")))
            AddFiles("probe:" + Path.GetFileName(dir), Directory.GetFiles(dir, "*.trulic"));
        foreach (var file in Directory.GetFiles(Path.Combine(root, "samples", "bad"), "*.trulic"))
            AddFiles("bad:" + Path.GetFileNameWithoutExtension(file), [file]);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}generated{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Append(Path.Combine(root, "README.md")))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (var (key, snippet) in DocKeys(relative, File.ReadAllText(file)))
                programs[$"doc:{relative}#{key}"] =
                    [($"{relative}#{key}.trulic", DocSnippetChecker.Prepare(snippet.Code))];
        }
        return programs;
    }

    /// <summary>
    /// Each checked snippet of a document, named by the module it declares
    /// (<c>Docs.Inference</c>), with <c>~2</c>, <c>~3</c> after a name the
    /// document declares again. A block's position in the file would rename
    /// every later block when one is added above it; the module name stays.
    /// A block that declares no module is named by a hash of its text.
    /// </summary>
    internal static IEnumerable<(string Key, DocSnippet Snippet)> DocKeys(string relative, string markdown)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var snippet in DocSnippetExtractor.Extract(relative, markdown))
        {
            if (snippet.IsIgnored) continue;
            var module = System.Text.RegularExpressions.Regex.Match(
                snippet.Code, @"^\s*module\s+([A-Za-z_][\w.]*)", System.Text.RegularExpressions.RegexOptions.Multiline);
            var name = module.Success
                ? module.Groups[1].Value
                : "block-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(snippet.Code)))[..8].ToLowerInvariant();
            var count = seen[name] = seen.TryGetValue(name, out var before) ? before + 1 : 1;
            yield return (count == 1 ? name : $"{name}~{count}", snippet);
        }
    }
}
