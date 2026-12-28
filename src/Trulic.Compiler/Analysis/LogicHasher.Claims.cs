using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    /// <summary>
    /// The claim key's hash of the <c>forall</c> block <paramref name="block"/> of <paramref name="subject"/>, with the
    /// declarations it refers to folded into <paramref name="seed"/>. The key keys the proof cache and seeds sampling, so
    /// its form writes each application of <c>it</c> as a call of <paramref name="subject"/> by name.
    /// </summary>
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

    /// <summary>The key of the claim <paramref name="block"/>: <paramref name="seed"/> with the example rows of its subject
    /// and the examples the claim names. An example edit changes which inputs run, but must not reseed the random
    /// draws.</summary>
    internal static ulong WithExampleInputs(ulong seed, ImmutableArray<BoundVerify> verify, BoundForall block, string self,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        var hashes = targetHashes as SourceHashes;
        var references = new HashSet<string>(StringComparer.Ordinal);
        var text = new StringBuilder();
        var examples = new HashSet<string>(StringComparer.Ordinal);
        var analysis = hashes is null ? null : BoundFor(self, hashes)?.Analysis;
        var form = new HirForm(analysis, text, references) { ExampleOwners = examples };
        foreach (var row in verify.SelectMany(block => block.Rows))
        {
            text.Append('[');
            foreach (var input in row.Inputs) form.Node(input);
            text.Append(']');
        }
        new HirForm(analysis, new StringBuilder(), references) { ExampleOwners = examples }.Node(block);
        return WithExamples(seed, text, references, examples, self, hashes);
    }

    /// <summary>The hash of <paramref name="row"/> on top of <paramref name="seed"/>: the row, the declarations it refers
    /// to, and the examples it names.</summary>
    internal static ulong RowHash(ulong seed, BoundVerifyRow row, string self, IReadOnlyDictionary<string, ulong> targetHashes) =>
        RowHashWithDependencies(seed, row, self, targetHashes, out _, out _, out _);

    /// <summary>The hash of <paramref name="row"/> on top of <paramref name="seed"/>, along with the row's own
    /// structural hash, direct declaration references, and named-example owner types.</summary>
    internal static ulong RowHashWithDependencies(
        ulong seed,
        BoundVerifyRow row,
        string self,
        IReadOnlyDictionary<string, ulong> targetHashes,
        out ulong rowOwnHash,
        out HashSet<string> references,
        out HashSet<string> exampleOwners)
    {
        if (row is null) throw new ArgumentNullException(nameof(row));
        var hashes = targetHashes as SourceHashes
            ?? throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
        references = new HashSet<string>(StringComparer.Ordinal);
        exampleOwners = new HashSet<string>(StringComparer.Ordinal);
        if (BoundFor(self, hashes) is { } bound)
            CollectBoundReferences(row, bound.Analysis, references, examples: exampleOwners);
        rowOwnHash = HirNodeHash(row);
        var combined = Combine(FoldQualified(seed, references, self, hashes), rowOwnHash);
        if (exampleOwners.Count == 0)
            return combined;
        var pendingExamples = new HashSet<string>(exampleOwners, StringComparer.Ordinal);
        var expandedRefs = new HashSet<string>(references, StringComparer.Ordinal);
        return WithExamples(combined, new StringBuilder(), expandedRefs, pendingExamples, self, hashes);
    }

    /// <summary>The hash of an attached record <c>example</c> value judgement, folding its own body, referenced
    /// declarations, nested examples, and owner type hash.</summary>
    internal static ulong ExampleJudgementHash(
        BoundExample example,
        string ownerFqn,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, ulong> targetHashes,
        out ulong ownHash,
        out HashSet<string> references,
        out HashSet<string> exampleOwners,
        bool includeNestedReferences = false)
    {
        if (example is null) throw new ArgumentNullException(nameof(example));
        var hashes = targetHashes as SourceHashes
            ?? throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
        references = new HashSet<string>(StringComparer.Ordinal);
        exampleOwners = new HashSet<string>(StringComparer.Ordinal);
        var text = new StringBuilder(128);
        new HirForm(analysis, text, references) { ExampleOwners = exampleOwners }.Node(example);
        ownHash = HashText(text.ToString());
        hashes.TryGetValue(ownerFqn, out var ownerHash);
        var combined = Combine(FoldQualified(ownerHash, references, ownerFqn, hashes), ownHash);
        if (exampleOwners.Count == 0)
            return combined;
        var pendingExamples = new HashSet<string>(exampleOwners, StringComparer.Ordinal);
        var expandedRefs = includeNestedReferences ? references : new HashSet<string>(references, StringComparer.Ordinal);
        return WithExamples(combined, new StringBuilder(), expandedRefs, pendingExamples, ownerFqn, hashes);
    }

    /// <summary>The hash of a transitions <c>init</c> seed value judgement, folding its field initializers, referenced
    /// declarations, nested examples, and owner type hash.</summary>
    internal static ulong InitSeedJudgementHash(
        ImmutableArray<BoundFieldInit> initRecord,
        string ownerFqn,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, ulong> targetHashes,
        out ulong ownHash,
        out HashSet<string> references,
        out HashSet<string> exampleOwners)
    {
        var hashes = targetHashes as SourceHashes
            ?? throw new ArgumentException("Dependency folding requires source-bound hashes from ComputeTargetHashes.", nameof(targetHashes));
        references = new HashSet<string>(StringComparer.Ordinal);
        exampleOwners = new HashSet<string>(StringComparer.Ordinal);
        var text = new StringBuilder(128);
        var form = new HirForm(analysis, text, references) { ExampleOwners = exampleOwners };
        foreach (var field in initRecord)
            form.Node(field);
        ownHash = HashText(text.ToString());
        hashes.TryGetValue(ownerFqn, out var ownerHash);
        var combined = Combine(FoldQualified(ownerHash, references, ownerFqn, hashes), ownHash);
        if (exampleOwners.Count == 0)
            return combined;
        var pendingExamples = new HashSet<string>(exampleOwners, StringComparer.Ordinal);
        var expandedRefs = new HashSet<string>(references, StringComparer.Ordinal);
        return WithExamples(combined, new StringBuilder(), expandedRefs, pendingExamples, ownerFqn, hashes);
    }

    /// <summary><paramref name="seed"/> with <paramref name="text"/> and the examples of the records
    /// <paramref name="examples"/> names, which can use other examples. Their values do not enter a type's Logic
    /// Hash.</summary>
    private static ulong WithExamples(
        ulong seed, StringBuilder text, HashSet<string> references, HashSet<string> examples, string self, SourceHashes? hashes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (hashes is not null && examples.Count > 0)
        {
            var owners = examples.OrderBy(name => name, StringComparer.Ordinal).ToArray();
            examples.Clear();
            foreach (var owner in owners)
            {
                if (!seen.Add(owner) || BoundFor(owner, hashes) is not { } module) continue;
                var record = module.Declarations.OfType<BoundRecordDecl>()
                    .FirstOrDefault(d => module.Name + "." + d.Name == owner);
                if (record is null) continue;
                var nested = new HirForm(module.Analysis, text, references) { ExampleOwners = examples };
                foreach (var example in record.Examples) nested.Node(example);
            }
        }
        var key = Combine(seed, HashText(text.ToString()));
        return hashes is null ? key : FoldQualified(key, references, self, hashes);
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
                if (!type.Synthesized)
                    AddDeclaredType(type.Bind(analysis), references);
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
                && RejectionForms.Resolve(rejection) is { Owner: not null } form
                && RejectionForms.WrittenOwner(form, RejectionScope.For(analysis.Module, analysis.BuiltOver)) is { DeclaringModule: { } module } domain)
            {
                references.Add(module + "." + domain.Name);
            }
        }
    }

    private sealed class ClaimRows
    {
        private readonly HashSet<BoundNode> _applications = new(ByReference.Instance);

        private ClaimRows(string subject) => Subject = subject;

        internal string Subject { get; }

        internal bool Applies(BoundNode node) => _applications.Contains(node);

        internal static ClaimRows Of(BoundForall block, BoundFunctionDecl subject)
        {
            var rows = new ClaimRows(subject.Name);
            foreach (var row in block.Rows)
            {
                foreach (var node in HirWalk.DescendantsAndSelf(row))
                {
                    if ((node is BoundCall call && HirBinder.Unwrap(call.Callee) is BoundIt)
                        || (node is BoundIt && subject.Parameters.Length == 0))
                        rows._applications.Add(node);
                }
            }
            return rows;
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
                    // Reuse the retired flag after the absent tag list (ADR-0080) to preserve existing proof keys and seeds.
                    _out.Absent();
                    _out.Flag(expectation.NeverRejects);
                    if (expectation.Law is not null)
                        Node(expectation.Law);
                    break;
                case BoundExpectationItem item:
                    _out.Open("item");
                    Node(item.Field);
                    Node(item.Predicate);
                    _out.Flag(item.WrittenSyntax is { ColonBound: true });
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
                    foreach (var input in application.Inputs) _out.Number(input.Slot);
                    Nodes(application.Arguments);
                    break;
                case BoundCall call:
                    _out.Open("call");
                    Node(call.Callee);
                    foreach (var input in call.Inputs) _out.Number(input.Slot);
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
                    // Only an expected payload holds items; any other record keeps the hash of an earlier build.
                    if (!record.Items.IsEmpty)
                        Nodes(record.Items);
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
                    _out.Flag(!some.Synthesized && SyntaxView.Of(some.Syntax) is SomePatternSyntax { NoPayload: true });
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
                    foreach (var parameter in lambda.Parameters)
                        _out.Text(parameter.Name);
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
                    _out.Flag(!somePattern.Synthesized && SyntaxView.Of(somePattern.Syntax) is SomePatternSyntax { NoPayload: true });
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
            IReadOnlyList<TypeReferenceSyntax>? headArgs = node.Synthesized ? null : SyntaxView.Of(node.Syntax) switch
            {
                QualifiedNameExpressionSyntax { HeadTypeArguments.Count: > 0 } qualified => qualified.HeadTypeArguments,
                CasePatternSyntax { HeadTypeArguments.Count: > 0 } casePattern => casePattern.HeadTypeArguments,
                _ => null,
            };
            if (headArgs is not null)
            {
                for (var i = 0; i < headArgs.Count; i++)
                    WriteTypeSpelling(headArgs[i].Format());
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
