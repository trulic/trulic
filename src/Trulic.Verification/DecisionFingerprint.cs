using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification;

internal sealed record ReferenceFingerprint(string Identity, string? Contents);

internal sealed record DecisionFingerprint(string Definition, string Decision, string Answer, ReferenceFingerprint[] References,
    string Module, string Kind, string Declaration, string Content, string Dependencies, string? Implementations,
    RowEvidence?[]? Evidence)
{
    public int PeerCount { get; init; }

    /// <summary>The title around a row, or the title or name of the target itself.</summary>
    public string? Section { get; init; }

    /// <summary>The subject of an example without its name and its checks. A renamed subject keeps it.</summary>
    public string? Subject { get; init; }

    /// <summary>The parameters, in order, of a function or of each command that an example names, by command and number of parameters.
    /// An input without a label takes its meaning from them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[][]>? Parameters { get; init; }

    /// <summary>The places that a tag protected in the project, as a digest.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Protection { get; init; }

    /// <summary>The titles that had an equal example in the same declaration, with a marker or not. The review does not cover those.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Peers { get; init; }

    internal bool Complete =>
        Implementations is not null && References.All(reference => reference?.Contents is not null) &&
        Enum.TryParse<SyntaxKind>(Kind, out var kind) && Enum.IsDefined(kind) &&
        (DecisionFingerprintBuilder.IsSpecification(kind)
            ? Evidence is { Length: > 0 } && Evidence.All(row => row?.Strength is "proof" or "sample" or "example")
            : Evidence is null);
}

internal sealed class DecisionFingerprintBuilder(AnalysisResult analysis, string? root, IReadOnlyList<ImplFile> implementations)
{
    private readonly Lazy<(Dictionary<string, ulong> Hashes, Dictionary<string, HashSet<string>> Edges)> _graph =
        new(() =>
        {
            var (own, edges) = LogicHasher.BuildReferenceGraph(analysis.Hir);
            return (LogicHasher.TransitiveHashes(own, edges), edges);
        });

    private readonly Dictionary<string, HashSet<SyntaxNode>> _exits = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, string> _subjects = [];
    private readonly Dictionary<SyntaxNode, string> _forms = [];

    private HashSet<SyntaxNode> PossibleExits(BoundModule module)
    {
        if (_exits.TryGetValue(module.Name, out var cached)) return cached;
        var exits = new HashSet<SyntaxNode>();
        var canReject = BindingUseAnalyzer.CanReject(module, parsed => analysis.Analyses?.TryFor(parsed));
        foreach (var statement in module.Declarations.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundStmt>())
        {
            if (statement.Synthesized) continue;
            if (statement is BoundReturn or BoundReject ||
                canReject(statement is BoundIf conditional ? conditional.Condition : statement))
                exits.Add(statement.Syntax);
        }
        _exits.Add(module.Name, exits);
        return exits;
    }

    private string? HostDependencies(HashSet<string> references, DecisionTarget target)
    {
        if (implementations.Count == 0) return "";
        var reached = new HashSet<string>(references, StringComparer.Ordinal);
        var pending = new Stack<string>(references);
        while (pending.TryPop(out var name))
            if (_graph.Value.Edges.TryGetValue(name, out var edges))
                foreach (var edge in edges)
                    if (reached.Add(edge)) pending.Push(edge);

        var modules = analysis.Hir.Where(m => m.Declarations.OfType<BoundFunctionDecl>()
            .Any(f => f.Kind == FunctionKind.Extern && (reached.Contains(m.Name + "." + f.Name) ||
                target.Module == m.Name && (target.Declaration == f.Name || target.Owner.Kind == SyntaxKind.ModuleHeader))))
            .Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var files = implementations.Where(f => modules.Contains(f.Module)).ToArray();
        return files.Any(f => f.Digest is null) ? null : ExternImplPaths.DigestOf(files) ?? "";
    }

    internal static string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // Fast path for plain ASCII JSON strings (no JSON escaping or HTML-sensitive characters that System.Text.Json escapes).
    internal static string Digest(string? value)
    {
        if (value is not null && value.Length <= 254 && IsPlainJsonAscii(value))
        {
            Span<byte> utf8 = stackalloc byte[value.Length + 2];
            utf8[0] = (byte)'"';
            for (var i = 0; i < value.Length; i++)
                utf8[i + 1] = (byte)value[i];
            utf8[value.Length + 1] = (byte)'"';
            Span<byte> hash = stackalloc byte[32];
            SHA256.TryHashData(utf8, hash, out _);
            return Convert.ToHexString(hash);
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    }

    private static bool IsPlainJsonAscii(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            // System.Text.Json default encoder escapes <, >, &, +, ', ", \, control chars (< 0x20), and non-ASCII (>= 0x7F).
            if (c < 0x20 || c >= 0x7F || c is '"' or '\\' or '<' or '>' or '&' or '+' or '\'')
                return false;
        }
        return true;
    }

    public (string Answer, ReferenceFingerprint[] References, bool Available) Record(BusinessDecision decision)
    {
        var fields = decision.Definition!.Details;
        var answer = Digest(new
        {
            decision.Question,
            Fields = fields.Where(f => f.Key is "decision" or "date" or "because" or "method" or "team")
                .OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new { f.Key, f.Text, f.Reason }),
        });
        var references = new List<ReferenceFingerprint>();
        var available = true;
        foreach (var field in fields.Where(f => f.Key == "reference" && f.Reference is null))
        {
            var destination = analysis.Decisions.Destination(field.Node);
            string? contents = "";
            if (!TrackerLinkSubstitution.LooksLikeTrackerRef(field.Text!, out _) &&
                !Uri.TryCreate(field.Text, UriKind.Absolute, out _))
            {
                contents = null;
                if (destination is null || root is null) available = false;
                else
                {
                    try
                    {
                        using var stream = File.OpenRead(Path.Combine(root, destination));
                        contents = Convert.ToHexString(SHA256.HashData(stream));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { available = false; }
                }
            }
            references.Add(new(Digest(new { field.Text, field.Reason }), contents));
        }
        return (answer, references.OrderBy(r => r.Identity, StringComparer.Ordinal).ToArray(), available);
    }

    public DecisionFingerprint Target(BusinessDecision decision, DecisionTarget target,
        (string Answer, ReferenceFingerprint[] References, bool Available) record, DecisionEvidence? evidence)
    {
        var module = analysis.Hir.First(m => m.Name == target.Module);
        var owner = target.Owner;
        var ignored = new HashSet<SyntaxNode>();
        var parts = evidence is null ? Slice(owner, ignored, PossibleExits(module)).ToArray() : Specification(owner).ToArray();
        var claim = owner.Kind == SyntaxKind.VerifyForallBlock ? owner : owner.FirstAncestor(SyntaxKind.VerifyForallBlock);
        ulong[]? domain = null;
        var references = new HashSet<string>(StringComparer.Ordinal);
        var examples = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
        var exampleReferences = new HashSet<string>(StringComparer.Ordinal);
        if (owner.Kind == SyntaxKind.IfStatement && owner.ChildNode(SyntaxKind.ElseClause) is { } alternative)
            ignored.Add(alternative);
        var declaredName = NameOf(owner);
        foreach (var node in module.Declarations.Where(d => !d.Synthesized))
            Collect(node);
        // A transition proof assumes the host's domain, independently of the arrows it tests.
        ulong? hostDomain = null;
        if (claim is not null && owner.FirstAncestor(SyntaxKind.TransitionsBlock) is not null)
        {
            BoundDecl? host = module.Declarations.FirstOrDefault(d => d.Name == target.Declaration && Includes(d.Syntax, claim)) switch
            {
                BoundRecordDecl aggregate => aggregate with { Transitions = null },
                BoundUnionDecl union => union with { Transitions = null },
                _ => null,
            };
            if (host is not null)
            {
                hostDomain = LogicHasher.HirNodeHash(host);
                references.UnionWith(LogicHasher.ExecutableReferences(host, module.Analysis));
            }
        }
        var subject = module.Name + "." + target.Declaration;
        if (owner.Kind == SyntaxKind.ExampleBlock) references.Add(subject);
        else if (evidence is not null) references.Remove(subject);
        // A named example can call the subject independently. A read of the host type does not invoke its transitions.
        if (owner.FirstAncestor(SyntaxKind.TransitionsBlock) is not null) exampleReferences.Remove(subject);
        references.UnionWith(exampleReferences);
        var dependencies = references.Order(StringComparer.Ordinal).Where(r => _graph.Value.Hashes.ContainsKey(r))
            .Select(r => new { Name = r, Hash = _graph.Value.Hashes[r] })
            .Concat(examples.Select(e => new { Name = e.Key, Hash = e.Value }));
        var declaration = evidence is null ? null : module.Declarations.FirstOrDefault(d => d.Name == target.Declaration);
        return new(Digest(decision.Module), Digest(decision.Marker.Name), record.Answer, record.References,
            Digest(target.Module), owner.Kind.ToString(), Digest(target.Declaration),
            Digest(new { Path = Branches(owner), Domain = domain, Parts = parts.Select(part => LogicHasher.DecisionForm(part, Omit)) }),
            Digest(new { Host = hostDomain, Dependencies = dependencies }), HostDependencies(references, target), evidence?.Rows)
        {
            PeerCount = decision.Targets.Count(t => t.Module == target.Module && t.Owner.Kind == owner.Kind &&
                (evidence is null || t.Declaration == target.Declaration)),
            Section = SectionOf(owner),
            Subject = declaration is null ? null : SubjectOf(declaration.Syntax),
            Parameters = ParameterNames(),
        };

        Dictionary<string, string[][]>? ParameterNames()
        {
            var named = parts.SelectMany(p => p.DescendantTokens()).Where(t => t.Kind == TokenKind.TypeIdentifier).Select(t => t.Value).ToHashSet();
            (string Command, string[] Names)[] callables = declaration switch
            {
                BoundFunctionDecl function => [("", [.. function.Parameters.Select(p => p.Name)])],
                BoundRecordDecl { Transitions: { } block } => Commands(block),
                BoundUnionDecl { Transitions: { } block } => Commands(block),
                _ => [],
            };
            var names = callables.Where(c => c.Names.Length > 1).GroupBy(c => (c.Command, c.Names.Length), c => c.Names.Select(Digest).ToArray())
                .ToDictionary(g => Digest(new { g.Key.Command, g.Key.Length }), g => g.ToArray());
            return names.Count == 0 ? null : names;

            // Each overload counts, because a wrong guess of the called one would keep the approval of another case.
            (string, string[])[] Commands(BoundTransitions block) => block.Decorating
                ? [.. block.Lent.Where(t => named.Contains(t.Name)).Select(t => (t.Name, t.Parameters.Select(p => p.Name).ToArray()))]
                : [.. block.Entries.Where(e => named.Contains(e.Name)).Select(e => (e.Name, e.Parameters.Select(p => p.Name).ToArray()))];
        }

        bool Omit(SyntaxElement element) =>
            element == declaredName ||
            element is SyntaxNode child && (evidence is null && (IsSpecification(child) || child.Kind == SyntaxKind.ExampleBlock) ||
                ignored.Contains(child));

        void IncludeExamples(BoundNode root, BoundModule context)
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (ExampleIsolationAnalyzer.ExampleReadBy(node, context) is not ({ } type, var name) ||
                    context.Analysis.ResolvedDeclarationOf(type) is not { } ownerType) continue;
                var key = ownerType.ModuleName + "." + ownerType.Name + "." + name;
                if (examples.ContainsKey(key)) continue;
                var source = analysis.Hir.First(m => m.Name == ownerType.ModuleName);
                var example = source.DeclarationsOf<BoundRecordDecl>().FirstOrDefault(d => d.Name == ownerType.Name)?
                    .Examples.FirstOrDefault(e => e.Name == name);
                if (example is null) continue;
                examples.Add(key, LogicHasher.HirNodeHash(example));
                exampleReferences.UnionWith(LogicHasher.ExecutableReferences(example, source.Analysis));
                IncludeExamples(example, source);
            }
        }

        void Collect(BoundNode node)
        {
            if (node.Synthesized || evidence is null && IsSpecification(node.Syntax) ||
                ignored.Any(skip => Includes(skip, node.Syntax))) return;
            if (node is BoundForall block && node.Syntax == claim)
                domain = block.Bindings.Select(LogicHasher.HirNodeHash).ToArray();
            if (parts.Any(p => Includes(p, node.Syntax)) && !ignored.Any(skip => Includes(node.Syntax, skip)))
            {
                references.UnionWith(LogicHasher.ExecutableReferences(node, module.Analysis));
                if (evidence is not null) IncludeExamples(node, module);
                return;
            }
            foreach (var child in HirWalk.Children(node)) Collect(child);
        }
    }

    /// <summary>The value of <see cref="DecisionFingerprint.Peers"/> for the current source.</summary>
    internal string[]? Peers(DecisionTarget target)
    {
        var owner = target.Owner;
        if (!IsSpecification(owner) ||
            analysis.Hir.First(m => m.Name == target.Module).Declarations.FirstOrDefault(d => d.Name == target.Declaration) is not { } declaration)
            return null;
        var peers = declaration.Syntax.DescendantNodesAndSelf().Where(n => n.Kind == owner.Kind && FormOf(n) == FormOf(owner)).Select(n => SectionOf(n)!)
            .Where(section => section != SectionOf(owner)).Distinct().Order(StringComparer.Ordinal).ToArray();
        return peers.Length == 0 ? null : peers;
    }

    private string FormOf(SyntaxNode example) => _forms.TryGetValue(example, out var known) ? known
        : _forms[example] = Digest(Specification(example).Select(part => LogicHasher.DecisionForm(part, element => element == NameOf(example))));

    /// <summary>The name of a target. The title of a block or a claim is wording: it helps to find the target and does not belong to the case.</summary>
    private static SyntaxToken? NameOf(SyntaxNode owner) =>
        owner.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock ? owner.ChildToken(TokenKind.StringLiteral)
            : (SyntaxView.Of(owner) as DeclarationSyntax)?.NameToken;

    private static string? SectionOf(SyntaxNode owner) => owner.Kind switch
    {
        SyntaxKind.VerifyRow => Digest(owner.Parent?.ChildToken(TokenKind.StringLiteral)?.Value),
        SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock => Digest(NameOf(owner)?.Value),
        SyntaxKind.ExampleBlock => Digest((SyntaxView.Of(owner) as ExampleBlockSyntax)?.Name),
        _ => null,
    };

    private string SubjectOf(SyntaxNode declaration)
    {
        if (_subjects.TryGetValue(declaration, out var known)) return known;
        var name = (SyntaxView.Of(declaration) as DeclarationSyntax)?.NameToken;
        return _subjects[declaration] = Digest(LogicHasher.DecisionForm(declaration,
            part => part == name || part is SyntaxNode child && IsSpecification(child)));
    }

    private static IEnumerable<bool> Branches(SyntaxNode node)
    {
        for (; node.Parent is { } parent; node = parent)
            if (parent.Kind == SyntaxKind.IfStatement)
                yield return node.Kind == SyntaxKind.ElseClause;
    }

    private static bool Includes(SyntaxNode parent, SyntaxNode node) =>
        parent.Tree == node.Tree && parent.Span.Start <= node.Span.Start && parent.Span.End >= node.Span.End;

    internal static IEnumerable<SyntaxNode> History(SyntaxNode node)
    {
        if (node.Kind != SyntaxKind.VerifyRow || node.Parent is null)
        {
            yield return node;
            yield break;
        }
        var steps = node.Parent.ChildNodes(SyntaxKind.VerifyRow).TakeWhile(r => r != node).Append(node).ToArray();
        var start = steps.Length - 1;
        while (start > 0 && SyntaxView.Of(steps[start]) is VerifyRowSyntax { ContinuesHistory: true }) start--;
        for (var i = start; i < steps.Length; i++) yield return steps[i];
    }

    internal static bool IsSpecification(SyntaxNode node) => IsSpecification(node.Kind);

    internal static bool IsSpecification(SyntaxKind kind) =>
        kind is SyntaxKind.VerifyRow or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock or SyntaxKind.ExampleBlock;

    private static IEnumerable<SyntaxNode> Specification(SyntaxNode owner)
    {
        if (owner.FirstAncestor(SyntaxKind.VerifyForallBlock) is { } claim)
            foreach (var part in claim.ChildNodes().Where(n => n.Kind is SyntaxKind.ForallBindingList or SyntaxKind.WhereClause))
                yield return part;
        foreach (var step in History(owner)) yield return step;
    }

    private static IEnumerable<SyntaxNode> ArmConditions(SyntaxNode arm)
    {
        if (SyntaxView.Of(arm) is MatchArmSyntax { Pattern: { } pattern }) yield return pattern.Node;
        if (arm.ChildNode(SyntaxKind.TablePatternList) is { } patterns) yield return patterns;
        if (arm.ChildNode(SyntaxKind.GuardClause) is { } guard) yield return guard;
    }

    private static IEnumerable<SyntaxNode> Slice(SyntaxNode owner, HashSet<SyntaxNode> ignored, HashSet<SyntaxNode> exits)
    {
        if (owner.Kind == SyntaxKind.ModuleHeader)
            owner = owner.Parent!;
        yield return owner;
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Read(SyntaxNode node)
        {
            foreach (var name in node.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression))
                foreach (var token in name.ChildTokens(TokenKind.Identifier)) names.Add(token.Value);
        }
        bool CanExit(SyntaxNode node) => node.DescendantNodesAndSelf().Any(exits.Contains);
        Read(owner);
        for (var child = owner; child.Parent is { } parent; child = parent)
        {
            if (parent.Kind is SyntaxKind.IfStatement && SyntaxView.Of(parent) is IfStatementSyntax { Condition: { } guard })
            {
                Read(guard.Node);
                yield return guard.Node;
            }
            if (parent.Kind is SyntaxKind.MatchArm or SyntaxKind.TableRow)
                foreach (var part in ArmConditions(parent))
                {
                    Read(part);
                    yield return part;
                }
            foreach (var previous in parent.ChildNodes().TakeWhile(n => n != child).Reverse())
            {
                if (previous.Kind == SyntaxKind.TransitionArrow)
                {
                    foreach (var source in previous.Children.TakeWhile(c => c is not SyntaxToken { Kind: TokenKind.Arrow }).OfType<SyntaxNode>())
                        yield return source;
                    if (previous.ChildNode(SyntaxKind.GuardClause) is { } predicate) yield return predicate;
                }
                else if (parent.Kind == SyntaxKind.TransitionArrow &&
                    parent.Children.TakeWhile(c => c is not SyntaxToken { Kind: TokenKind.Arrow }).Contains(previous))
                    yield return previous;
                else if (previous.Kind is SyntaxKind.CheckClause or SyntaxKind.GuardClause or SyntaxKind.ParameterList ||
                    SyntaxView.Of(previous) is LetStatementSyntax { Name: { } name } && names.Contains(name))
                {
                    Read(previous);
                    yield return previous;
                }
                else if (parent.Kind == SyntaxKind.Block && CanExit(previous))
                {
                    // Preserve nesting and which paths exit, but not the values those paths return.
                    foreach (var exit in previous.DescendantNodesAndSelf().Where(n => n.Kind is SyntaxKind.ReturnStatement or SyntaxKind.RejectStatement))
                        ignored.UnionWith(exit.ChildNodes());
                    foreach (var node in previous.DescendantNodesAndSelf().Reverse())
                    {
                        if (ignored.Any(skip => Includes(skip, node))) continue;
                        if (node.Kind == SyntaxKind.NameExpression &&
                            (node.FirstAncestor(SyntaxKind.LetStatement) is not { } enclosing || !Includes(previous, enclosing)))
                            Read(node);
                        if (SyntaxView.Of(node) is LetStatementSyntax { Name: { } binding })
                        {
                            if (names.Contains(binding) || CanExit(node)) Read(node);
                            else ignored.Add(node);
                        }
                    }
                    yield return previous;
                }
                else if (parent.Kind is SyntaxKind.MatchExpression or SyntaxKind.TableExpression)
                {
                    var guards = previous.Kind is SyntaxKind.MatchArm or SyntaxKind.TableRow
                        ? ArmConditions(previous) : [previous];
                    foreach (var part in guards)
                    {
                        Read(part);
                        yield return part;
                    }
                }
            }
        }
    }
}
