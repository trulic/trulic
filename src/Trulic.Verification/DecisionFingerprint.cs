using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification;

internal sealed record DecisionFingerprint(string Definition, string Decision, string Answer, string References,
    string Module, string Kind, string Declaration, string Content, string Dependencies,
    string? Inputs, string? Observations, string? Strength);

internal sealed class DecisionFingerprintBuilder(AnalysisResult analysis, string? root)
{
    private readonly Lazy<IReadOnlyDictionary<string, ulong>> _hashes =
        new(() => LogicHasher.ComputeBoundTargetHashes(analysis.Hir));

    internal static string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public (string Answer, string References, bool Available) Record(BusinessDecision decision)
    {
        var fields = decision.Definition!.Details;
        var answer = Digest(new
        {
            decision.Question,
            Fields = fields.Where(f => f.Key is "decision" or "date" or "because" or "method" or "team")
                .OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new { f.Key, f.Text, f.Reason }),
        });
        var references = new List<string>();
        var available = true;
        foreach (var field in fields.Where(f => f.Key == "reference" && f.Reference is null))
        {
            var destination = analysis.Decisions.Destination(field.Node);
            string? contents = null;
            if (!TrackerLinkSubstitution.LooksLikeTrackerRef(field.Text!, out _) &&
                !Uri.TryCreate(field.Text, UriKind.Absolute, out _))
            {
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
            references.Add(Digest(new { field.Text, field.Reason, contents }));
        }
        references.Sort(StringComparer.Ordinal);
        return (answer, Digest(references), available);
    }

    public DecisionFingerprint Target(BusinessDecision decision, DecisionTarget target,
        (string Answer, string References, bool Available) record, DecisionEvidence? evidence)
    {
        var module = analysis.Hir.First(m => m.Name == target.Module);
        var owner = target.Owner;
        var parts = evidence is null ? Slice(owner).ToArray() : History(owner).ToArray();
        var references = new HashSet<string>(StringComparer.Ordinal);
        var excluded = owner.Kind == SyntaxKind.IfStatement ? owner.ChildNode(SyntaxKind.ElseClause) : null;
        var declaredName = (SyntaxView.Of(owner) as DeclarationSyntax)?.NameToken;
        if (evidence is null)
        {
            foreach (var node in module.Declarations.Where(d => !d.Synthesized))
                Collect(node);
        }
        var dependencies = references.Order(StringComparer.Ordinal).Where(r => _hashes.Value.ContainsKey(r))
            .Select(r => new { Name = r, Hash = _hashes.Value[r] });
        return new(Digest(decision.Module), Digest(decision.Marker.Name), record.Answer, record.References,
            Digest(target.Module), owner.Kind.ToString(), Digest(target.Declaration),
            Digest(new { Path = Branches(owner), Parts = parts.Select(part => LogicHasher.DecisionForm(part, Omit)) }),
            Digest(dependencies),
            evidence?.Inputs, evidence?.Observations, evidence?.Strength);

        bool Omit(SyntaxElement element) =>
            element == declaredName ||
            element is SyntaxNode child && (evidence is null && (IsSpecification(child) || child.Kind == SyntaxKind.ExampleBlock) ||
                child == excluded);

        void Collect(BoundNode node)
        {
            if (node.Synthesized || IsSpecification(node.Syntax) ||
                excluded is not null && Includes(excluded, node.Syntax)) return;
            if (parts.Any(p => Includes(p, node.Syntax)) &&
                (excluded is null || !Includes(node.Syntax, excluded)))
            {
                references.UnionWith(LogicHasher.ExecutableReferences(node, module.Analysis));
                return;
            }
            foreach (var child in HirWalk.Children(node)) Collect(child);
        }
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

    internal static bool IsSpecification(SyntaxNode node) =>
        node.Kind is SyntaxKind.VerifyRow or SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock;

    private static IEnumerable<SyntaxNode> Slice(SyntaxNode owner)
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
        Read(owner);
        for (var child = owner; child.Parent is { } parent; child = parent)
        {
            if (parent.Kind is SyntaxKind.IfStatement && SyntaxView.Of(parent) is IfStatementSyntax { Condition: { } guard })
            {
                Read(guard.Node);
                yield return guard.Node;
            }
            if (parent.Kind is SyntaxKind.MatchArm or SyntaxKind.TableRow)
                foreach (var part in parent.ChildNodes().TakeWhile(n => n != child && n.Kind != SyntaxKind.DecisionGroup))
                {
                    Read(part);
                    yield return part;
                }
            foreach (var previous in parent.ChildNodes().TakeWhile(n => n != child).Reverse())
            {
                if (previous.Kind is SyntaxKind.CheckClause or SyntaxKind.GuardClause or SyntaxKind.ParameterList ||
                    SyntaxView.Of(previous) is LetStatementSyntax { Name: { } name } && names.Contains(name))
                {
                    Read(previous);
                    yield return previous;
                }
                else if (parent.Kind == SyntaxKind.Block && previous.Kind == SyntaxKind.IfStatement)
                {
                    foreach (var condition in previous.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.IfStatement))
                        if (SyntaxView.Of(condition) is IfStatementSyntax { Condition: { } test })
                        {
                            Read(test.Node);
                            yield return test.Node;
                        }
                }
                else if (parent.Kind is SyntaxKind.MatchExpression or SyntaxKind.TableExpression)
                {
                    var guards = previous.Kind is SyntaxKind.MatchArm or SyntaxKind.TableRow
                        ? previous.ChildNodes().TakeWhile(n => n.Kind is not (SyntaxKind.Block or SyntaxKind.ReturnStatement or
                            SyntaxKind.ExpressionStatement or SyntaxKind.RejectStatement or SyntaxKind.DecisionGroup))
                        : [previous];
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
