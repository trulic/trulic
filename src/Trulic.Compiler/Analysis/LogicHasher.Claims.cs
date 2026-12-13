using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    /// <summary>
    /// The claim key's hash of the <c>forall</c> block <paramref name="block"/> of <paramref name="subject"/>, with the
    /// declarations it refers to folded into <paramref name="seed"/>. The key keys the proof cache and seeds sampling, so
    /// its form is pinned: it writes each application of <c>it</c> as a call of <paramref name="subject"/> by name, and
    /// a node <see cref="ClaimRows"/> reads at its place takes its type and symbol from there and names no receiver
    /// function.
    /// </summary>
    public static ulong ClaimHash(
        ulong seed,
        ForallBlock block,
        FunctionDecl subject,
        string self,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        if (block is null) throw new ArgumentNullException(nameof(block));
        if (subject is null) throw new ArgumentNullException(nameof(subject));
        var rows = ClaimRows.Of(block, subject);
        if (targetHashes is SourceHashes source)
            seed = FoldClaimReferences(seed, block, rows, self, source);
        else if (targetHashes is not null)
            throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
        var form = new StringBuilder(256);
        new SyntaxForm(form, specification: false, claim: rows).Node(block);
        return Combine(seed, HashText(form.ToString()));
    }

    private static ulong FoldClaimReferences(ulong seed, ForallBlock block, ClaimRows rows, string self, SourceHashes hashes)
    {
        if (AnalysisFor(self, hashes) is not { } analysis) return seed;
        var references = new HashSet<string>(StringComparer.Ordinal);
        new SyntaxForm(new StringBuilder(256), specification: true, claim: rows, visit: node =>
        {
            if (node is ItExpr && rows.Applies(node)) return;
            AddBoundReferences(node, analysis, references, atPlace: rows.ReadsAtPlace(node));
        }).Node(block);
        return FoldQualified(seed, references, self, hashes);
    }

    /// <summary>What the claim key reads specially in a function's <c>forall</c> block: the applications of <c>it</c> in
    /// its rows, and the nodes read at their place. Those are the block, its rows and expectations, and each expression
    /// and statement of a row with the arms, table rows and indexed segments it holds; a leaf, a pattern, the parameters
    /// of a lambda and every node of a kind not listed in <see cref="Reach"/> are read on the node.</summary>
    internal sealed class ClaimRows
    {
        private readonly HashSet<AstNode> _applications = new(ByReference.Instance);
        private readonly HashSet<AstNode> _atPlace = new(ByReference.Instance);
        private readonly FunctionDecl _subject;

        private ClaimRows(FunctionDecl subject) => _subject = subject;

        internal string Subject => _subject.Name;

        /// <summary>Whether <paramref name="node"/> is <c>it(…)</c>, or a bare <c>it</c>, applying the function.</summary>
        internal bool Applies(AstNode node) => _applications.Contains(node);

        internal bool ReadsAtPlace(AstNode node) => _atPlace.Contains(node);

        internal static ClaimRows Of(ForallBlock block, FunctionDecl subject)
        {
            var rows = new ClaimRows(subject);
            rows._atPlace.Add(block);
            foreach (var assertion in block.Assertions)
            {
                rows._atPlace.Add(assertion);
                foreach (var input in assertion.Inputs) rows.Reach(input);
                var expected = assertion.Expected;
                rows._atPlace.Add(expected);
                rows.Reach(expected.EqualityValue);
                rows.Reach(expected.RejectsValue);
                rows.ReachAll(expected.EmitsValues);
                foreach (var item in expected.PatternItems ?? [])
                {
                    rows._atPlace.Add(item);
                    rows.Reach(item.Field);
                    rows.Reach(item.Predicate);
                }
            }
            return rows;
        }

        private void ReachAll<T>(IReadOnlyList<T>? nodes) where T : AstNode
        {
            if (nodes is null) return;
            foreach (var node in nodes) Reach(node);
        }

        private void Reach(AstNode? node)
        {
            if (node is null) return;
            if (SubjectApplications.AppliedFunction(node, _subject) is not null)
            {
                _applications.Add(node);
                _atPlace.Add(node);
                if (node is CallExpr application) ReachAll(application.Arguments);
                return;
            }
            switch (node)
            {
                case CallExpr call:
                    Reach(call.Target);
                    ReachAll(call.Arguments);
                    break;
                case BinaryExpr binary:
                    Reach(binary.Left);
                    Reach(binary.Right);
                    break;
                case UnaryExpr unary:
                    Reach(unary.Operand);
                    break;
                case MemberAccessExpr member:
                    Reach(member.Object);
                    break;
                case IndexExpr index:
                    Reach(index.Collection);
                    Reach(index.Index);
                    break;
                case ListExpr list:
                    ReachAll(list.Elements);
                    break;
                case IfExpr @if:
                    Reach(@if.Condition);
                    Reach(@if.ThenBranch);
                    Reach(@if.ElseBranch);
                    break;
                case SomeExpr some:
                    Reach(some.Value);
                    break;
                case RoundedExpr rounded:
                    Reach(rounded.Operand);
                    Reach(rounded.Increment);
                    break;
                case LambdaExpr lambda:
                    Reach(lambda.Body);
                    break;
                case WithExpr with:
                    Reach(with.Base);
                    ReachAll(with.Assignments);
                    break;
                case ConstructExpr construct:
                    ReachAll(construct.Assignments);
                    break;
                case FieldAssignment assignment:
                    Reach(assignment.Value);
                    break;
                case IndexedFieldAssignment indexed:
                    foreach (var segment in indexed.Segments)
                    {
                        if (segment.Index is null) continue;
                        _atPlace.Add(segment);
                        Reach(segment.Index);
                    }
                    Reach(indexed.Value);
                    break;
                case MatchExpr match:
                    Reach(match.Subject);
                    foreach (var arm in match.Arms)
                    {
                        _atPlace.Add(arm);
                        Reach(arm.Guard);
                        Reach(arm.Body);
                    }
                    break;
                case TableExpr table:
                    ReachAll(table.InputVars);
                    foreach (var row in table.Rows)
                    {
                        _atPlace.Add(row);
                        Reach(row.Result);
                    }
                    break;
                case Block block:
                    ReachAll(block.Statements);
                    Reach(block.TrailingExpr);
                    break;
                case ExprStatement statement:
                    Reach(statement.Expression);
                    break;
                case ReturnStatement @return:
                    Reach(@return.Value);
                    break;
                case LetStatement let:
                    Reach(let.Value);
                    break;
                case IfStatement ifStatement:
                    Reach(ifStatement.Condition);
                    Reach(ifStatement.ThenBlock);
                    Reach(ifStatement.ElseBlock);
                    break;
                case EmitStatement emit:
                    Reach(emit.Event);
                    break;
                case RejectStatement reject:
                    Reach(reject.Error);
                    break;
                default:
                    return;
            }
            _atPlace.Add(node);
        }

        private sealed class ByReference : IEqualityComparer<AstNode>
        {
            public static readonly ByReference Instance = new();

            public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

            public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
