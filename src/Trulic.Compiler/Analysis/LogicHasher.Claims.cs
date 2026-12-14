using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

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
        BoundModule? bound = null;
        if (targetHashes is SourceHashes source)
            bound = BoundFor(self, source);
        else if (targetHashes is not null)
            throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
        var boundBlock = bound?.Node(block) as BoundForall ?? new UnboundHir(bound).Forall(block);
        var boundSubject = bound?.Node(subject) as BoundFunctionDecl ?? new UnboundHir(bound).Function(subject);
        return ClaimHash(seed, boundBlock, boundSubject, self, targetHashes);
    }

    /// <summary>As <see cref="ClaimHash(ulong, ForallBlock, FunctionDecl, string, IReadOnlyDictionary{string, ulong}?)"/>,
    /// over typed HIR.</summary>
    internal static ulong ClaimHash(
        ulong seed,
        BoundForall block,
        BoundFunctionDecl subject,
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
        new ClaimForm(form, rows).Node(block);
        return Combine(seed, HashText(form.ToString()));
    }

    private static ulong FoldClaimReferences(ulong seed, BoundForall block, ClaimRows rows, string self, SourceHashes hashes)
    {
        if (BoundFor(self, hashes) is not { } bound) return seed;
        var references = new HashSet<string>(StringComparer.Ordinal);
        CollectClaimReferences(block, rows, bound.Analysis, references);
        return FoldQualified(seed, references, self, hashes);
    }

    private static void CollectClaimReferences(
        BoundNode? node, ClaimRows rows, ModuleAnalysis analysis, HashSet<string> references)
    {
        if (node is null) return;
        switch (node)
        {
            case BoundConversion conversion:
                CollectClaimReferences(conversion.Operand, rows, analysis, references);
                return;
            case BoundLanding landing:
                CollectClaimReferences(landing.Operand, rows, analysis, references);
                return;
            case BoundPresentRead read:
                CollectClaimReferences(read.Operand, rows, analysis, references);
                return;
            case BoundIt when rows.Applies(node):
                return;
            case BoundCall applied when rows.Applies(applied):
                AddDeclaredType(applied.Type, references);
                foreach (var argument in applied.Arguments)
                    CollectClaimReferences(argument, rows, analysis, references);
                return;
        }

        switch (node)
        {
            case BoundTypeRef type:
                AddDeclaredType(type.Type, references);
                if (!type.Synthesized && type.Syntax is TypeRef written)
                    AddDeclaredType(analysis.BindType(written), references);
                break;
            case BoundForallBinding binding:
                AddDeclaredType(binding.Type, references);
                break;
            case BoundLet let:
                AddDeclaredType(let.Type, references);
                break;
            case BoundPattern pattern:
                AddDeclaredType(pattern.Type, references);
                break;
            case BoundCheck check:
                if (check.Rejects is { } checkRejects) AddRejectionOwner(checkRejects);
                break;
            case BoundReject reject:
                if (reject.Error is { } rejectError) AddRejectionOwner(rejectError);
                break;
            case BoundExpectation expectation:
                if (expectation.Rejects is { } expectedRejects) AddRejectionOwner(expectedRejects);
                break;
            case BoundExpr expression:
                AddDeclaredType(expression.Type, references);
                switch (expression)
                {
                    case BoundReference reference:
                        AddSymbol(reference.Symbol);
                        break;
                    case BoundPath path:
                        AddSymbol(path.Head);
                        AddSymbol(path.Symbol);
                        break;
                    case BoundMemberAccess member:
                        AddSymbol(member.Symbol);
                        break;
                    case BoundCall call:
                        if (!rows.ReadsAtPlace(call) || !call.IsReceiverCall)
                            AddSymbol(call.Target);
                        break;
                }
                break;
        }

        foreach (var child in HirWalk.Children(node))
            CollectClaimReferences(child, rows, analysis, references);

        void AddSymbol(BoundSymbol? symbol)
        {
            switch (symbol)
            {
                case BoundDeclarationSymbol declaration:
                    references.Add(declaration.Module + "." + declaration.Name);
                    break;
                case BoundVariantSymbol variant:
                    AddDeclaredType(variant.Owner, references);
                    break;
                case BoundExampleSymbol example:
                    AddDeclaredType(example.Owner, references);
                    break;
                case BoundMemberSymbol member:
                    AddDeclaredType(member.Owner, references);
                    break;
            }
        }

        void AddRejectionOwner(BoundExpr rejection)
        {
            if (!rejection.Synthesized
                && RejectionForms.Resolve(rejection.Syntax) is { Owner: not null } form
                && RejectionForms.WrittenOwner(form, RejectionScope.For(analysis.Module, analysis.BuiltOver)) is { DeclaringModule: { } module } domain)
            {
                references.Add(module + "." + domain.Name);
            }
        }
    }

    /// <summary>What the claim key reads specially in a function's <c>forall</c> block: the applications of <c>it</c> in
    /// its rows, and the nodes read at their place. Those are the block, its rows and expectations, and each expression
    /// and statement of a row with the arms, table rows and indexed segments it holds; a leaf, a pattern, the parameters
    /// of a lambda and every node of a kind not listed in <see cref="Reach"/> are read on the node.</summary>
    internal sealed class ClaimRows
    {
        private readonly HashSet<BoundNode> _applications = new(ByReference.Instance);
        private readonly HashSet<BoundNode> _atPlace = new(ByReference.Instance);
        private readonly BoundFunctionDecl _subject;

        private ClaimRows(BoundFunctionDecl subject) => _subject = subject;

        internal string Subject => _subject.Name;

        /// <summary>Whether <paramref name="node"/> is <c>it(…)</c>, or a bare <c>it</c>, applying the function.</summary>
        internal bool Applies(BoundNode node) => _applications.Contains(node);

        internal bool ReadsAtPlace(BoundNode node) => _atPlace.Contains(node);

        internal static ClaimRows Of(BoundForall block, BoundFunctionDecl subject)
        {
            var rows = new ClaimRows(subject);
            rows._atPlace.Add(block);
            foreach (var row in block.Rows)
            {
                rows._atPlace.Add(row);
                foreach (var input in row.Inputs) rows.Reach(input.Value);
                var expected = row.Expectation;
                rows._atPlace.Add(expected);
                rows.Reach(expected.Equality);
                rows.Reach(expected.Rejects);
                rows.ReachAll(expected.Emits);
                if (expected.PatternItems is { } items)
                {
                    foreach (var item in items)
                    {
                        rows._atPlace.Add(item);
                        rows.Reach(item.Field);
                        rows.Reach(item.Predicate);
                    }
                }
            }
            return rows;
        }

        private bool IsSubjectApplication(BoundNode node) =>
            (node is BoundCall call && HirBinder.Unwrap(call.Callee) is BoundIt)
            || (node is BoundIt && _subject.Parameters.Length == 0);

        private void ReachAll<T>(ImmutableArray<T> nodes) where T : BoundNode
        {
            foreach (var node in nodes) Reach(node);
        }

        private void ReachAll<T>(ImmutableArray<T>? nodes) where T : BoundNode
        {
            if (nodes is { } present) ReachAll(present);
        }

        private void Reach(BoundNode? node)
        {
            if (node is null) return;
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            if (IsSubjectApplication(node))
            {
                _applications.Add(node);
                _atPlace.Add(node);
                if (node is BoundCall application) ReachAll(application.Arguments);
                return;
            }
            switch (node)
            {
                case BoundCall call:
                    Reach(call.Callee);
                    ReachAll(call.Arguments);
                    break;
                case BoundBinary binary:
                    Reach(binary.Left);
                    Reach(binary.Right);
                    break;
                case BoundUnary unary:
                    Reach(unary.Operand);
                    break;
                case BoundMemberAccess member:
                    if (member.WrittenPath is not null)
                        return;
                    Reach(member.Object);
                    break;
                case BoundIndex index:
                    Reach(index.Collection);
                    Reach(index.Index);
                    break;
                case BoundList list:
                    ReachAll(list.Elements);
                    break;
                case BoundConditional conditional:
                    Reach(conditional.Condition);
                    Reach(conditional.Then);
                    Reach(conditional.Else);
                    break;
                case BoundSome some:
                    Reach(some.Value);
                    break;
                case BoundRounded rounded:
                    Reach(rounded.Operand);
                    Reach(rounded.Increment);
                    break;
                case BoundLambda lambda:
                    Reach(lambda.Body);
                    break;
                case BoundWith with:
                    Reach(with.Base);
                    ReachAll(with.Updates);
                    break;
                case BoundRecord record:
                    ReachAll(record.Fields);
                    break;
                case BoundMap map:
                    ReachAll(map.Entries);
                    break;
                case BoundFieldInit init:
                    Reach(init.Value);
                    break;
                case BoundIndexedFieldUpdate indexed:
                    foreach (var segment in indexed.Segments)
                    {
                        if (segment.Index is null) continue;
                        _atPlace.Add(segment);
                        Reach(segment.Index);
                    }
                    Reach(indexed.Value);
                    break;
                case BoundMatch match:
                    Reach(match.Subject);
                    foreach (var arm in match.Arms)
                    {
                        _atPlace.Add(arm);
                        Reach(arm.Guard);
                        Reach(arm.Body);
                    }
                    break;
                case BoundTable table:
                    ReachAll(table.Inputs);
                    foreach (var row in table.Rows)
                    {
                        _atPlace.Add(row);
                        Reach(row.Result);
                    }
                    break;
                case BoundBlock block:
                    ReachAll(block.Statements);
                    Reach(block.Result);
                    break;
                case BoundExpressionStatement statement:
                    Reach(statement.Expression);
                    break;
                case BoundReturn @return:
                    Reach(@return.Value);
                    break;
                case BoundLet let:
                    Reach(let.Value);
                    break;
                case BoundIf ifStatement:
                    Reach(ifStatement.Condition);
                    Reach(ifStatement.Then);
                    Reach(ifStatement.Else);
                    break;
                case BoundEmit emit:
                    Reach(emit.Event);
                    break;
                case BoundReject reject:
                    Reach(reject.Error);
                    break;
                default:
                    return;
            }
            _atPlace.Add(node);
        }

        private sealed class ByReference : IEqualityComparer<BoundNode>
        {
            public static readonly ByReference Instance = new();

            public bool Equals(BoundNode? x, BoundNode? y) => ReferenceEquals(x, y);

            public int GetHashCode(BoundNode obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>Writes the pinned claim-key form of a <see cref="BoundForall"/> directly from HIR.</summary>
    private sealed class ClaimForm
    {
        private readonly LogicText _out;
        private readonly ClaimRows _claim;

        internal ClaimForm(StringBuilder text, ClaimRows claim)
        {
            _out = new LogicText(text);
            _claim = claim;
        }

        internal void Node(BoundNode? node)
        {
            if (node is null)
            {
                _out.Absent();
                return;
            }
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);

            switch (node)
            {
                case BoundForall forall:
                    _out.Open("forall");
                    _out.Text(forall.Name);
                    Nodes(forall.Bindings);
                    Node(forall.Where);
                    Nodes(forall.Rows);
                    break;
                case BoundForallBinding binding:
                    _out.Open("binding");
                    _out.Text(binding.Name);
                    WriteTypeSpelling(binding.TypeSpelling);
                    break;
                case BoundVerifyRow row:
                    _out.Open("row");
                    _out.Builder.Append('[');
                    foreach (var input in row.Inputs)
                        Node(input.Value);
                    _out.Builder.Append(']');
                    Node(row.Expectation);
                    _out.Flag(row.SubjectExplicit);
                    _out.Flag(row.StartsFromState);
                    break;
                case BoundRowInput input:
                    Node(input.Value);
                    return;
                case BoundExpectation expectation:
                    _out.Open("expect");
                    Node(expectation.Equality);
                    _out.Text(expectation.Comparison);
                    OptionalNodes(expectation.PatternItems);
                    Node(expectation.Rejects);
                    OptionalNodes(expectation.Emits);
                    OptionalNodes(expectation.TaggedWith);
                    _out.Flag(expectation.NotTagged);
                    break;
                case BoundExpectationItem item:
                    _out.Open("item");
                    Node(item.Field);
                    Node(item.Predicate);
                    _out.Flag(item.Syntax is VerifyPatternItem { ColonBound: true });
                    _out.Texts(item.BoundPath);
                    break;
                case BoundTag tag:
                    _out.Open("tag");
                    _out.Text(tag.Name);
                    Nodes(tag.Arguments);
                    break;
                case BoundTypeRef type:
                    WriteTypeSpelling(type.Spelling);
                    return;
                case BoundLiteral literal:
                    _out.Open("literal");
                    _out.Number((long)literal.Kind);
                    _out.Text(literal.Value);
                    break;
                case BoundIt when _claim.Applies(node):
                    _out.Open("call");
                    _out.Open("id");
                    _out.Text(_claim.Subject);
                    _out.Close();
                    _out.Builder.Append("[]");
                    break;
                case BoundIt:
                    _out.Open("it");
                    break;
                case BoundCall application when _claim.Applies(application):
                    _out.Open("call");
                    _out.Open("id");
                    _out.Text(_claim.Subject);
                    _out.Close();
                    Nodes(application.Arguments);
                    break;
                case BoundCall call:
                    _out.Open("call");
                    Node(call.Callee);
                    Nodes(call.Arguments);
                    break;
                case BoundFieldReference { WrittenWithSelf: true } selfField:
                    if (selfField.SelfObject is { } selfObj)
                    {
                        _out.Open("member");
                        Node(selfObj);
                        _out.Text(selfField.Name);
                    }
                    else if (selfField.WrittenPath is { } selfParts)
                    {
                        _out.Open("path");
                        _out.Texts(selfParts);
                        WriteHeadTypeArguments(selfField);
                    }
                    else
                    {
                        _out.Open("id");
                        _out.Text(selfField.Name);
                    }
                    break;
                case BoundReference reference:
                    _out.Open("id");
                    _out.Text(reference.Name);
                    break;
                case BoundPath path:
                    _out.Open("path");
                    _out.Texts(path.Parts);
                    WriteHeadTypeArguments(path);
                    break;
                case BoundMemberAccess member:
                    if (member.WrittenPath is { } memberParts)
                    {
                        _out.Open("path");
                        _out.Texts(memberParts);
                        WriteHeadTypeArguments(member);
                    }
                    else
                    {
                        _out.Open("member");
                        Node(member.Object);
                        _out.Text(member.Member);
                    }
                    break;
                case BoundBinary binary:
                    _out.Open("binary");
                    Node(binary.Left);
                    _out.Text(binary.Operator);
                    Node(binary.Right);
                    break;
                case BoundUnary unary:
                    _out.Open("unary");
                    _out.Text(unary.Operator);
                    Node(unary.Operand);
                    break;
                case BoundIndex index:
                    _out.Open("index");
                    Node(index.Collection);
                    Node(index.Index);
                    break;
                case BoundFieldInit init:
                    _out.Open("assign");
                    _out.Texts(init.Path);
                    Node(init.Key);
                    Node(init.Value);
                    break;
                case BoundPathSegment segment:
                    _out.Open("segment");
                    _out.Text(segment.Field);
                    Node(segment.Index);
                    break;
                case BoundIndexedFieldUpdate indexed:
                    _out.Open("update");
                    Nodes(indexed.Segments);
                    Node(indexed.Value);
                    break;
                case BoundWith with:
                    _out.Open("with");
                    Node(with.Base);
                    Nodes(with.Updates);
                    break;
                case BoundMatch match:
                    _out.Open("match");
                    Node(match.Subject);
                    Nodes(match.Arms);
                    break;
                case BoundMatchArm arm:
                    _out.Open("arm");
                    Node(arm.Pattern);
                    Node(arm.Guard);
                    Node(arm.Body);
                    break;
                case BoundTable table:
                    _out.Open("table");
                    Nodes(table.Inputs);
                    Nodes(table.Rows);
                    break;
                case BoundTableRow row:
                    _out.Open("tablerow");
                    Nodes(row.Patterns);
                    Node(row.Result);
                    break;
                case BoundRecord record:
                    _out.Open("construct");
                    Node(record.Written);
                    Nodes(record.Fields);
                    _out.Flag(record.Bare);
                    break;
                case BoundMap map:
                    _out.Open("construct");
                    Node(map.Written);
                    Nodes(map.Entries);
                    _out.Flag(false);
                    break;
                case BoundSome some:
                    _out.Open("some");
                    Node(some.Value);
                    _out.Flag(some.Syntax is SomeExpr { NoPayload: true });
                    break;
                case BoundNone:
                    _out.Open("none");
                    break;
                case BoundConditional conditional:
                    _out.Open("if");
                    Node(conditional.Condition);
                    Node(conditional.Then);
                    Node(conditional.Else);
                    break;
                case BoundList list:
                    _out.Open("list");
                    Nodes(list.Elements);
                    break;
                case BoundLambda lambda:
                    _out.Open("lambda");
                    _out.Text(lambda.Parameter);
                    Node(lambda.Body);
                    break;
                case BoundRounded rounded:
                    _out.Open("rounded");
                    Node(rounded.Operand);
                    _out.Text(rounded.Mode);
                    _out.Number(rounded.DecimalPlaces);
                    Node(rounded.Increment);
                    break;
                case BoundBlock block:
                    if (block.Form == BoundBlockForm.ExpressionStatement && block.Statements.IsEmpty && block.Result is not null)
                    {
                        _out.Open("stmt");
                        Node(block.Result);
                    }
                    else if (block.Form == BoundBlockForm.Statement && block.Statements.Length == 1 && block.Result is null)
                    {
                        Node(block.Statements[0]);
                        return;
                    }
                    else
                    {
                        _out.Open("block");
                        Nodes(block.Statements);
                        Node(block.Result);
                    }
                    break;
                case BoundLet let:
                    _out.Open("let");
                    _out.Text(let.Name);
                    Node(let.Annotation);
                    Node(let.Value);
                    break;
                case BoundReturn @return:
                    _out.Open("return");
                    Node(@return.Value);
                    break;
                case BoundReject reject:
                    _out.Open("reject");
                    Node(reject.Error);
                    break;
                case BoundEmit emit:
                    _out.Open("emit");
                    Node(emit.Event);
                    break;
                case BoundIf @if:
                    _out.Open("ifstmt");
                    Node(@if.Condition);
                    Node(@if.Then);
                    Node(@if.Else);
                    break;
                case BoundExpressionStatement statement:
                    _out.Open("stmt");
                    Node(statement.Expression);
                    break;
                case BoundWildcardPattern:
                    _out.Open("id");
                    _out.Text("_");
                    break;
                case BoundBinderPattern binder:
                    _out.Open("id");
                    _out.Text(binder.Name);
                    break;
                case BoundAsPattern @as:
                    _out.Open("as");
                    Node(@as.Inner);
                    Node(@as.Binder);
                    break;
                case BoundLiteralPattern literalPattern:
                    Node(literalPattern.Value);
                    return;
                case BoundValuePattern valuePattern:
                    Node(valuePattern.Value);
                    return;
                case BoundNonePattern:
                    _out.Open("none");
                    break;
                case BoundSomePattern somePattern:
                    _out.Open("some");
                    Node(somePattern.Value);
                    _out.Flag(somePattern.Syntax is SomeExpr { NoPayload: true });
                    break;
                case BoundComparisonPattern comparison:
                    _out.Open("binary");
                    Node(comparison.Subject);
                    _out.Text(comparison.Operator);
                    Node(comparison.Operand);
                    break;
                case BoundTypeCasePattern typeCase:
                    _out.Open("typecase");
                    Node(typeCase.CaseType);
                    break;
                case BoundRecordPattern recordPattern:
                    _out.Open("construct");
                    if (recordPattern.Head is not null)
                        Node(recordPattern.Head);
                    else
                        WriteTypeSpelling(recordPattern.WrittenTypeName);
                    Nodes(recordPattern.Fields);
                    _out.Flag(recordPattern.Head is null);
                    break;
                case BoundRecordPatternField patternField:
                    _out.Open("assign");
                    _out.Texts(patternField.Path);
                    _out.Absent();
                    Node(patternField.Pattern);
                    break;
                case BoundEnumPattern enumPattern:
                    if (enumPattern.WrittenPath is { } enumParts)
                    {
                        _out.Open("path");
                        _out.Texts(enumParts);
                        WriteHeadTypeArguments(enumPattern);
                    }
                    else
                    {
                        _out.Open("id");
                        _out.Text(enumPattern.Member);
                    }
                    break;
                case BoundVariantPattern variantPattern:
                    if (variantPattern.Head is not null)
                    {
                        _out.Open("call");
                        Node(variantPattern.Head);
                        Nodes(variantPattern.Payload);
                    }
                    else if (variantPattern.WrittenPath is { } variantParts)
                    {
                        _out.Open("path");
                        _out.Texts(variantParts);
                        WriteHeadTypeArguments(variantPattern);
                    }
                    else
                    {
                        _out.Open("id");
                        _out.Text(variantPattern.Variant);
                    }
                    break;
                case BoundErrorExpr error:
                    _out.Open("error");
                    Nodes(error.Children);
                    break;
                default:
                    throw new UnformedNodeException(node);
            }
            _out.Close();
        }

        private void WriteHeadTypeArguments(BoundNode node)
        {
            _out.Builder.Append('[');
            if (!node.Synthesized && node.Syntax is QualifiedIdentifierExpr { HeadTypeArguments.Count: > 0 } qualified)
            {
                for (var i = 0; i < qualified.HeadTypeArguments.Count; i++)
                    WriteTypeSpelling(qualified.HeadTypeArguments[i].Format());
            }
            _out.Builder.Append(']');
        }

        private void WriteTypeSpelling(string? spelling)
        {
            if (spelling is null)
            {
                _out.Absent();
                return;
            }
            var lt = spelling.IndexOf('<');
            if (lt < 0 || !spelling.EndsWith(">", StringComparison.Ordinal))
            {
                _out.Open("type");
                _out.Text(spelling);
                _out.Builder.Append("[]");
                _out.Close();
                return;
            }
            _out.Open("type");
            _out.Text(spelling.Substring(0, lt));
            _out.Builder.Append('[');
            var depth = 0;
            var start = lt + 1;
            var end = spelling.Length - 1;
            for (var i = start; i <= end; i++)
            {
                var c = i < end ? spelling[i] : ',';
                if (c == '<') depth++;
                else if (c == '>') depth--;
                else if (c == ',' && depth == 0)
                {
                    var part = spelling.Substring(start, i - start).Trim();
                    if (part.Length > 0)
                        WriteTypeSpelling(part);
                    start = i + 1;
                }
            }
            _out.Builder.Append(']');
            _out.Close();
        }

        private void Nodes<T>(ImmutableArray<T> nodes) where T : BoundNode
        {
            _out.Builder.Append('[');
            foreach (var node in nodes)
                Node(node);
            _out.Builder.Append(']');
        }

        private void OptionalNodes<T>(ImmutableArray<T>? nodes) where T : BoundNode
        {
            if (nodes is { } present) Nodes(present);
            else _out.Absent();
        }
    }
}
