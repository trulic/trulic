using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    /// <summary>The logic of a declaration in typed HIR, written as text, and the declarations it refers to. The form
    /// writes what each node means and leaves out spans, doc comments, <c>because</c> and rationale text,
    /// <c>fulfills</c> links, and visibility, which evidence keys add where it matters. A declaration's <c>verify</c>, <c>forall</c> and <c>example</c> blocks are its
    /// specification: <see cref="Logic"/> leaves them out and <see cref="Specification"/> writes them.</summary>
    private sealed class HirForm
    {
        private readonly LogicText _out;
        private readonly ModuleAnalysis? _analysis;
        private readonly Func<BoundNode, StringBuilder, bool>? _intercepted;
        private readonly bool _includeSlotLandings;
        private readonly bool _structural;
        private HashSet<string>? _references;
        internal HashSet<string>? ExampleOwners { get; init; }

        /// <summary>Whether a named example and a transition are references too, as <c>Module.Owner.Name</c>.</summary>
        internal bool NamesMembers { get; init; }

        internal HirForm(
            ModuleAnalysis? analysis,
            StringBuilder text,
            HashSet<string>? references,
            Func<BoundNode, StringBuilder, bool>? intercepted = null,
            bool includeSlotLandings = true,
            bool structural = false)
        {
            _analysis = analysis;
            _out = new LogicText(text);
            _references = references;
            _intercepted = intercepted;
            _includeSlotLandings = includeSlotLandings;
            _structural = structural;
        }

        /// <summary>Sends the references the form meets from now on to <paramref name="references"/>.</summary>
        internal void ReferTo(HashSet<string>? references) => _references = references;

        /// <summary>Writes <paramref name="declaration"/> without its specification.</summary>
        internal void Logic(BoundDecl declaration) => Node(declaration);

        /// <summary>Writes the specification blocks of <paramref name="declaration"/>, in the order of
        /// <see cref="SpecificationBlocks"/>.</summary>
        internal void Specification(BoundDecl declaration)
        {
            _out.Open("spec");
            foreach (var block in SpecificationBlocks(declaration))
                Node(block);
            _out.Close();
        }

        /// <summary>The <c>verify</c>, <c>forall</c> and <c>example</c> blocks of <paramref name="declaration"/>, its own
        /// first and then those of its <c>transitions</c> block.</summary>
        internal static IEnumerable<BoundNode> SpecificationBlocks(BoundDecl declaration)
        {
            switch (declaration)
            {
                case BoundFunctionDecl function:
                    foreach (var verify in function.Verify) yield return verify;
                    foreach (var forall in function.Forall) yield return forall;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var verify in alias.Verify) yield return verify;
                    break;
                case BoundProjectionDecl projection:
                    foreach (var verify in projection.Verify) yield return verify;
                    break;
                case BoundRecordDecl record:
                    foreach (var example in record.Examples) yield return example;
                    foreach (var block in TransitionSpecification(record.Transitions)) yield return block;
                    break;
                case BoundUnionDecl union:
                    foreach (var block in TransitionSpecification(union.Transitions)) yield return block;
                    break;
            }
        }

        private static IEnumerable<BoundNode> TransitionSpecification(BoundTransitions? transitions)
        {
            if (transitions is null) yield break;
            foreach (var verify in transitions.Verify) yield return verify;
            foreach (var forall in transitions.Forall) yield return forall;
        }

        internal void Node(BoundNode? node)
        {
            if (node is null)
            {
                _out.Absent();
                return;
            }
            if (_structural && node is BoundExpr expr)
            {
                node = HirBinder.Unwrap(expr);
                if (node is null)
                {
                    _out.Absent();
                    return;
                }
            }
            if (_intercepted is not null && _intercepted(node, _out.Builder))
                return;
            switch (node)
            {
                case BoundDecl declaration:
                    Declaration(declaration);
                    return;
                case BoundExpr expression:
                    Expression(expression);
                    return;
                case BoundStmt statement:
                    Statement(statement);
                    return;
                case BoundPattern pattern:
                    Pattern(pattern);
                    return;
                case BoundTypeRef type:
                    _out.Open("typeref");
                    _out.Text(type.Spelling);
                    if (!_structural)
                    {
                        Type(type.Type);
                        if (_analysis is not null && !type.Synthesized)
                            AddType(type.Bind(_analysis));
                    }
                    break;
                case BoundTag tag:
                    _out.Open("tag");
                    _out.Text(tag.Name);
                    // A tag edit to `redacts` changes the generated code and the evidence a build shows of the code that uses the tag.
                    _out.Flag(_analysis?.RedactingTags.Contains(tag.Site) == true);
                    Nodes(tag.Arguments);
                    break;
                case BoundField field:
                    _out.Open("field");
                    _out.Text(field.Name);
                    Node(field.Type);
                    Nodes(field.Tags);
                    Node(field.Default);
                    break;
                case BoundParameter parameter:
                    _out.Open("parameter");
                    _out.Text(parameter.Name);
                    Node(parameter.Type);
                    Nodes(parameter.Tags);
                    break;
                case BoundVariant variant:
                    _out.Open("variant");
                    _out.Text(variant.Name);
                    Nodes(variant.Fields);
                    break;
                case BoundEnumMember member:
                    _out.Open("member");
                    _out.Text(member.Name);
                    _out.Number(member.Value);
                    _out.Text(member.Alias);
                    break;
                case BoundImplementation implementation:
                    _out.Open("implements");
                    _out.Text(implementation.Trait);
                    foreach (var (traitField, source) in implementation.Mappings)
                    {
                        _out.Text(traitField);
                        _out.Texts(source);
                    }
                    break;
                case BoundCheck check:
                    _out.Open("check");
                    _out.Text(check.Label);
                    Node(check.Condition);
                    Node(check.Rejects);
                    if (check.Rejects is { } checkRejects) AddRejectionOwner(checkRejects);
                    break;
                case BoundExample example:
                    _out.Open("example");
                    _out.Text(example.Name);
                    Node(example.Type);
                    Nodes(example.Fields);
                    break;
                case BoundVerify verify:
                    _out.Open("verify");
                    _out.Text(verify.Name);
                    Nodes(verify.Rows);
                    break;
                case BoundVerifyRow row:
                    _out.Open("row");
                    if (row.ContinuesHistory)
                    {
                        _out.Text(row.Query is null ? "then" : "and");
                        if (row.Query is { } query)
                        {
                            _out.Text(query);
                            if (_analysis is not null)
                                _references?.Add($"{_analysis.Module.Name}.{query}");
                        }
                    }
                    if (row.GivenCount is { } count)
                    {
                        _out.Open("flow");
                        _out.Number(count);
                        Nodes(row.Participants);
                        _out.Close();
                    }
                    Nodes(row.Inputs);
                    if (!_structural && _includeSlotLandings)
                    {
                        foreach (var slot in row.Slots)
                            Slot(slot);
                    }
                    Node(row.Expectation);
                    _out.Flag(row.SubjectExplicit);
                    _out.Flag(row.StartsFromState);
                    break;
                case BoundRowInput input:
                    _out.Open("input");
                    Node(input.Value);
                    if (!_structural)
                    {
                        if (_includeSlotLandings && input.Slot is { } inputSlot) Slot(inputSlot);
                        else _out.Absent();
                    }
                    break;
                case BoundExpectation expectation:
                    _out.Open("expect");
                    Node(expectation.Equality);
                    _out.Text(expectation.Comparison);
                    OptionalNodes(expectation.PatternItems);
                    Node(expectation.Rejects);
                    if (expectation.Rejects is { } rejects) AddRejectionOwner(rejects);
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
                    _out.Texts(item.BoundPath);
                    _out.Flag(item.WrittenSyntax is { ColonBound: true });
                    break;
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
                    if (_structural)
                    {
                        _out.Text(binding.TypeSpelling);
                    }
                    else
                    {
                        _out.Text(binding.Declared?.Format());
                        Type(binding.Type);
                        _out.Flag(binding.UsedAtTwoTypes);
                    }
                    break;
                case BoundTransitions transitions:
                    _out.Open("transitions");
                    _out.Text(transitions.TargetField);
                    _out.Texts(transitions.Capabilities);
                    _out.Text(transitions.InitState);
                    OptionalNodes(transitions.InitRecord);
                    Nodes(transitions.Entries);
                    Nodes(transitions.Never);
                    Nodes(transitions.Handles);
                    _out.Flag(transitions.WholeRecord);
                    _out.Flag(transitions.Decorated);
                    _out.Flag(transitions.Decorating);
                    break;
                case BoundTransitionEntry entry:
                    _out.Open("entry");
                    _out.Text(entry.Name);
                    Nodes(entry.Parameters);
                    Nodes(entry.Arrows);
                    Node(entry.Clauses);
                    Node(entry.OtherwiseRejects);
                    if (entry.OtherwiseRejects is { } otherwise) AddRejectionOwner(otherwise);
                    Node(entry.HeadPattern);
                    _out.Text(entry.Binding);
                    break;
                case BoundTransitionArrow arrow:
                    _out.Open("arrow");
                    _out.Texts(arrow.Sources);
                    Nodes(arrow.SourcePatterns);
                    Node(arrow.Target);
                    Node(arrow.Guard);
                    Nodes(arrow.Checks);
                    Nodes(arrow.Updates);
                    if (!arrow.Events.IsEmpty) Nodes(arrow.Events);
                    _out.Flag(arrow.FromInit);
                    _out.Flag(arrow.FromAny);
                    _out.Flag(arrow.Inherited);
                    _out.Flag(arrow.ClauseCopy);
                    break;
                case BoundNeverTransition never:
                    _out.Open("never");
                    _out.Texts(never.Sources);
                    _out.Text(never.Target);
                    _out.Flag(never.Ever);
                    _out.Flag(never.FromInit);
                    break;
                case BoundHandlesGroup handles:
                    _out.Open("handles");
                    Node(handles.Union);
                    if (!handles.Key.IsEmpty) _out.Texts(handles.Key);
                    Nodes(handles.Facts);
                    if (!_structural)
                        Type(handles.ChannelType);
                    break;
                case BoundWhenHandler handler:
                    _out.Open("when");
                    _out.Text(handler.Variant);
                    _out.Text(handler.Binding);
                    Node(handler.Body);
                    break;
                case BoundImport import:
                    _out.Open("import");
                    _out.Text(import.Module);
                    _out.Text(import.Alias);
                    _out.Texts(import.Types);
                    break;
                case BoundPathSegment segment:
                    _out.Open("segment");
                    _out.Text(segment.Field);
                    Node(segment.Index);
                    break;
                case BoundMatchArm arm:
                    _out.Open("arm");
                    Node(arm.Pattern);
                    Node(arm.Guard);
                    Node(arm.Body);
                    break;
                case BoundTableRow row:
                    _out.Open("tablerow");
                    Nodes(row.Patterns);
                    Node(row.Result);
                    break;
                case BoundRecordPatternField field:
                    _out.Open("patternfield");
                    _out.Texts(field.Path);
                    Node(field.Pattern);
                    break;
                default:
                    throw new UnformedNodeException(node);
            }
            _out.Close();
        }

        private void Declaration(BoundDecl declaration)
        {
            switch (declaration)
            {
                case BoundFunctionDecl function:
                    _out.Open("function");
                    _out.Text(function.Name);
                    _out.Number((long)function.Kind);
                    Nodes(function.Parameters);
                    Node(function.ReturnType);
                    if (!function.Tags.IsEmpty) Nodes(function.Tags);
                    Nodes(function.ReturnTags);
                    Nodes(function.Rejects);
                    _out.Texts(function.Capabilities);
                    Nodes(function.Checks);
                    Node(function.Body);
                    if (_analysis is not null)
                        foreach (var channel in function.ChannelsIn(_analysis.RejectionDomains).Groups)
                            AddDomain(channel);
                    break;
                case BoundRecordDecl record:
                    _out.Open(record is BoundEntityDecl ? "entity" : "shape");
                    _out.Text(record.Name);
                    _out.Texts(record.TypeParameters);
                    Nodes(record.Traits);
                    Nodes(record.Fields);
                    Nodes(record.Checks);
                    Node(record.Transitions);
                    Nodes(record.Tags);
                    Nodes(record.Implementations);
                    if (record is BoundEntityDecl entity)
                    {
                        _out.Texts(entity.IdentityFields);
                        _out.Texts(entity.Identity);
                    }
                    break;
                case BoundUnionDecl union:
                    _out.Open("union");
                    _out.Text(union.Name);
                    _out.Texts(union.TypeParameters);
                    Nodes(union.Variants);
                    Nodes(union.TypeCases);
                    Node(union.Transitions);
                    break;
                case BoundErrorDecl error:
                    _out.Open("error");
                    _out.Text(error.Name);
                    Nodes(error.Variants);
                    break;
                case BoundEnumDecl @enum:
                    _out.Open("enum");
                    _out.Text(@enum.Name);
                    Nodes(@enum.Members);
                    break;
                case BoundTypeAliasDecl alias:
                    _out.Open("alias");
                    _out.Text(alias.Name);
                    Node(alias.Base);
                    Nodes(alias.Checks);
                    break;
                case BoundTraitDecl trait:
                    _out.Open("trait");
                    _out.Text(trait.Name);
                    Nodes(trait.Fields);
                    break;
                case BoundTagDecl tag:
                    _out.Open("tagdecl");
                    _out.Text(tag.Name);
                    _out.Flag(tag.Propagates);
                    _out.Flag(tag.Redacts);
                    if (!tag.Blocks.IsEmpty) _out.Texts(tag.Blocks);
                    Nodes(tag.Fields);
                    break;
                case BoundProjectionDecl projection:
                    _out.Open("projection");
                    _out.Text(projection.Name);
                    Node(projection.EventUnion);
                    Node(projection.Rejects);
                    Node(projection.Init);
                    Nodes(projection.Handlers);
                    break;
                case BoundConstDecl constant:
                    _out.Open("const");
                    _out.Text(constant.Name);
                    Node(constant.Type);
                    Nodes(constant.Tags);
                    Node(constant.Value);
                    break;
                case BoundUnknownDecl unknown:
                    _out.Open("unknown");
                    _out.Text(unknown.FormName);
                    break;
                default:
                    throw new UnformedNodeException(declaration);
            }
            _out.Close();
        }

        private void Expression(BoundExpr expression)
        {
            switch (expression)
            {
                case BoundLiteral literal:
                    _out.Open("literal");
                    _out.Number((long)literal.Kind);
                    _out.Text(literal.Value);
                    break;
                case BoundIt it:
                    _out.Open("it");
                    if (!_structural) Symbol(it.Applied);
                    break;
                case BoundFieldReference { WrittenWithSelf: true } selfField when _structural:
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
                    }
                    else
                    {
                        _out.Open("ref");
                        _out.Text(selfField.Name);
                    }
                    break;
                case BoundReference reference:
                    _out.Open("ref");
                    _out.Text(reference.Name);
                    if (!_structural) Symbol(reference.Symbol);
                    break;
                case BoundPath path:
                    _out.Open("path");
                    _out.Texts(path.Parts);
                    if (!_structural)
                    {
                        Symbol(path.Head);
                        Symbol(path.Symbol);
                    }
                    break;
                case BoundMemberAccess member:
                    if (_structural && member.WrittenPath is { } memberParts)
                    {
                        _out.Open("path");
                        _out.Texts(memberParts);
                    }
                    else
                    {
                        _out.Open("member");
                        Node(member.Object);
                        _out.Text(member.Member);
                        if (!_structural) Symbol(member.Symbol);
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
                case BoundCall call:
                    _out.Open("call");
                    Node(call.Callee);
                    foreach (var input in call.Inputs) _out.Number(input.Slot);
                    Nodes(call.Arguments);
                    if (!_structural)
                    {
                        Symbol(call.Target);
                        // The receiver is the callee's object: writing it again doubles the form at each call of a chain.
                        _out.Flag(call.IsReceiverCall);
                        Type(call.ReceiverType);
                    }
                    break;
                case BoundIndex index:
                    _out.Open("index");
                    Node(index.Collection);
                    Node(index.Index);
                    break;
                case BoundFieldInit init:
                    _out.Open("init");
                    _out.Texts(init.Path);
                    Node(init.Key);
                    Node(init.Value);
                    break;
                case BoundIndexedFieldUpdate update:
                    _out.Open("update");
                    Nodes(update.Segments);
                    Node(update.Value);
                    break;
                case BoundWith with:
                    _out.Open("with");
                    Node(with.Base);
                    Nodes(with.Updates);
                    break;
                case BoundMatch match:
                    _out.Open(match.IsFold ? "fold" : "match");
                    Node(match.Subject);
                    Nodes(match.Arms);
                    if (!_structural)
                    {
                        if (match.Handled is { } handled)
                        {
                            _out.Texts(handled.Kinds);
                            _out.Flag(handled.SubjectEmits);
                        }
                        else
                        {
                            _out.Absent();
                        }
                    }
                    break;
                case BoundTable table:
                    _out.Open("table");
                    Nodes(table.Inputs);
                    Nodes(table.Rows);
                    break;
                case BoundRecord record:
                    _out.Open("record");
                    Node(record.Written);
                    Nodes(record.Fields);
                    // Only an expected payload holds items; any other record keeps the hash of an earlier build.
                    if (!record.Items.IsEmpty)
                        Nodes(record.Items);
                    break;
                case BoundMap map:
                    _out.Open("map");
                    Node(map.Written);
                    Nodes(map.Entries);
                    break;
                case BoundSome some:
                    _out.Open("some");
                    Node(some.Value);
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
                case BoundSet set:
                    _out.Open("set");
                    Node(set.Written);
                    Nodes(set.Elements);
                    break;
                case BoundList list:
                    _out.Open("list");
                    Nodes(list.Elements);
                    break;
                case BoundLambda lambda:
                    _out.Open("lambda");
                    foreach (var parameter in lambda.Parameters)
                    {
                        _out.Text(parameter.Name);
                        if (!_structural) Type(parameter.Type);
                    }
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
                    _out.Open("block");
                    Nodes(block.Statements);
                    Node(block.Result);
                    break;
                case BoundConversion conversion:
                    _out.Open("convert");
                    Node(conversion.Operand);
                    _out.Conversion(conversion.Conversion);
                    if (_includeSlotLandings)
                        AddConversion(conversion.Conversion);
                    break;
                case BoundLanding landing:
                    _out.Open("landing");
                    Node(landing.Operand);
                    foreach (var alias in landing.Aliases)
                    {
                        _out.Text(alias.Module);
                        _out.Text(alias.Alias);
                        if (_includeSlotLandings)
                            _references?.Add(alias.Module + "." + alias.Alias);
                    }
                    _out.Flag(landing.ContainerElements);
                    break;
                case BoundPresentRead read:
                    _out.Open("present");
                    Node(read.Operand);
                    Type(read.OptionType);
                    break;
                case BoundErrorExpr error:
                    _out.Open("error");
                    Nodes(error.Children);
                    break;
                default:
                    throw new UnformedNodeException(expression);
            }
            if (!_structural)
            {
                if (_includeSlotLandings || expression is not (BoundLanding or BoundConversion))
                    Type(expression.Type);
                else
                    _out.Type(expression.Type);
            }
            _out.Close();
        }

        private void Statement(BoundStmt statement)
        {
            switch (statement)
            {
                case BoundLet let:
                    _out.Open("let");
                    _out.Text(let.Name);
                    Node(let.Annotation);
                    Node(let.Value);
                    if (!_structural) Type(let.Type);
                    break;
                case BoundReturn @return:
                    _out.Open("return");
                    Node(@return.Value);
                    break;
                case BoundReject reject:
                    _out.Open("reject");
                    Node(reject.Error);
                    if (reject.Error is { } rejectError) AddRejectionOwner(rejectError);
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
                case BoundExpressionStatement expression:
                    _out.Open("stmt");
                    Node(expression.Expression);
                    break;
                default:
                    throw new UnformedNodeException(statement);
            }
            _out.Close();
        }

        private void Pattern(BoundPattern pattern)
        {
            switch (pattern)
            {
                case BoundWildcardPattern:
                    _out.Open("p_");
                    break;
                case BoundBinderPattern binder:
                    _out.Open("pbind");
                    _out.Text(binder.Name);
                    if (!_structural) Symbol(binder.Symbol);
                    break;
                case BoundAsPattern @as:
                    _out.Open("pas");
                    Node(@as.Inner);
                    Node(@as.Binder);
                    break;
                case BoundLiteralPattern literal:
                    _out.Open("pliteral");
                    Node(literal.Value);
                    break;
                case BoundVariantPattern variant when _structural:
                    _out.Open("pcase");
                    if (variant.Head is not null)
                    {
                        Node(variant.Head);
                        Nodes(variant.Payload);
                    }
                    else if (variant.WrittenPath is { } variantParts)
                    {
                        _out.Texts(variantParts);
                    }
                    else
                    {
                        _out.Text(variant.Variant);
                    }
                    break;
                case BoundVariantPattern variant:
                    _out.Open("pvariant");
                    _out.Text(variant.Variant);
                    Symbol(variant.Symbol);
                    Node(variant.Head);
                    Nodes(variant.Payload);
                    break;
                case BoundEnumPattern member when _structural:
                    _out.Open("pcase");
                    if (member.WrittenPath is { } enumParts)
                        _out.Texts(enumParts);
                    else
                        _out.Text(member.Member);
                    break;
                case BoundEnumPattern member:
                    _out.Open("penum");
                    _out.Text(member.Member);
                    Symbol(member.Symbol);
                    break;
                case BoundRecordPattern record:
                    _out.Open("precord");
                    Node(record.Head);
                    Nodes(record.Fields);
                    if (!_structural) Type(record.Scalar);
                    break;
                case BoundSomePattern some:
                    _out.Open("psome");
                    Node(some.Value);
                    break;
                case BoundNonePattern:
                    _out.Open("pnone");
                    break;
                case BoundComparisonPattern comparison:
                    _out.Open("pcompare");
                    Node(comparison.Subject);
                    _out.Text(comparison.Operator);
                    Node(comparison.Operand);
                    break;
                case BoundTypeCasePattern typeCase:
                    _out.Open("ptype");
                    Node(typeCase.CaseType);
                    break;
                case BoundValuePattern value:
                    _out.Open("pvalue");
                    Node(value.Value);
                    break;
                default:
                    throw new UnformedNodeException(pattern);
            }
            if (!_structural)
            {
                Type(pattern.Type);
                Type(pattern.Slot);
                _out.Text(pattern.OwnerSpelling);
            }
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

        private void Slot(BoundRowSlot slot)
        {
            _out.Open("slot");
            _out.Text(slot.Name);
            _out.Number((long)slot.Kind);
            _out.Text(slot.Declared?.Format());
            Type(slot.Type);
            _out.Close();
        }

        private void Type(BoundType? type)
        {
            _out.Type(type);
            AddType(type);
        }

        private void Symbol(BoundSymbol? symbol)
        {
            _out.Symbol(symbol);
            if (NamesMembers && symbol switch
            {
                BoundExampleSymbol example => example.Owner,
                BoundMemberSymbol member => member.ExampleOwner,
                BoundTransitionSymbol transition => transition.Owner,
                _ => null,
            } is { Identity: BoundTypeIdentity.Declared owner })
                _references?.Add($"{owner.ModuleName}.{owner.Name}.{symbol!.Name}");
            switch (symbol)
            {
                case BoundDeclarationSymbol declaration:
                    _references?.Add(declaration.Module + "." + declaration.Name);
                    break;
                case BoundVariantSymbol variant:
                    AddType(variant.Owner);
                    break;
                case BoundExampleSymbol example:
                    AddType(example.Owner);
                    if (ExampleOwners is not null) AddDeclaredType(example.Owner, ExampleOwners);
                    break;
                case BoundMemberSymbol member:
                    AddType(member.Owner);
                    AddType(member.ExampleOwner);
                    if (ExampleOwners is not null) AddDeclaredType(member.ExampleOwner, ExampleOwners);
                    break;
                case BoundTransitionSymbol transition:
                    AddType(transition.Owner);
                    break;
            }
        }

        private void AddConversion(BoundConversionKind conversion)
        {
            switch (conversion)
            {
                case BoundConversionKind.ToTrait toTrait:
                    AddType(toTrait.Trait);
                    break;
                case BoundConversionKind.ToCase toCase:
                    AddType(toCase.Union);
                    break;
                case BoundConversionKind.Path path:
                    AddConversion(path.First);
                    AddConversion(path.Then);
                    break;
            }
        }

        // An inline rejection has no value symbol; the error that owns its case still matters.
        private void AddRejectionOwner(BoundExpr rejection)
        {
            if (_analysis is not null && _references is not null && !rejection.Synthesized
                && RejectionForms.Resolve(rejection) is { Owner: not null } form)
                AddDomain(RejectionForms.WrittenOwner(form, RejectionScope.For(_analysis.Module, _analysis.BuiltOver)));
        }

        private void AddDomain(VariantDomain? domain)
        {
            if (_references is not null && domain?.DeclaringModule is { } module)
                _references.Add(module + "." + domain.Name);
        }

        private void AddType(BoundType? type)
        {
            if (_references is not null)
                AddDeclaredType(type, _references);
        }
    }

    /// <summary>The logic form of <paramref name="node"/> as a declaration's form writes it, read with
    /// <paramref name="analysis"/>.</summary>
    internal static string HirFormOf(BoundNode node, ModuleAnalysis analysis)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        var text = new StringBuilder(256);
        new HirForm(analysis, text, new HashSet<string>(System.StringComparer.Ordinal)).Node(node);
        return text.ToString();
    }

    /// <summary>The logic form of <paramref name="node"/> in typed HIR.</summary>
    internal static string HirFormOf(BoundNode node)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        var text = new StringBuilder(256);
        new HirForm(analysis: null, text, references: null).Node(node);
        return text.ToString();
    }

    /// <summary>The logic form of <paramref name="node"/> in typed HIR, where <paramref name="intercept"/> writes any
    /// node it returns text for.</summary>
    internal static string HirFormOf(BoundNode node, System.Func<BoundNode, System.Func<BoundNode, string>, string?> intercept)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        if (intercept is null) throw new System.ArgumentNullException(nameof(intercept));
        string Form(BoundNode child)
        {
            var sb = new StringBuilder(256);
            new HirForm(analysis: null, sb, references: null, Intercepted).Node(child);
            return sb.ToString();
        }
        bool Intercepted(BoundNode child, StringBuilder sb)
        {
            if (intercept(child, Form) is not { } text) return false;
            sb.Append(text);
            return true;
        }
        return Form(node);
    }

    /// <summary>The Logic Hash of the typed HIR <paramref name="node"/>.</summary>
    internal static ulong HirNodeHash(BoundNode node)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        return HashText(HirFormOf(node));
    }

    /// <summary>The structural form of <paramref name="node"/> in HIR, leaving out typing, symbols, and implicit
    /// conversion/landing wrappers so typed and untyped HIR produce the same form.</summary>
    internal static string HirStructureFormOf(BoundNode node)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        var text = new StringBuilder(256);
        new HirForm(analysis: null, text, references: null, structural: true).Node(node);
        return text.ToString();
    }

    /// <summary>The structural form of <paramref name="node"/> in HIR, where <paramref name="intercept"/> writes any
    /// unwrapped node it returns text for.</summary>
    internal static string HirStructureFormOf(BoundNode node, System.Func<BoundNode, System.Func<BoundNode, string>, string?> intercept)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        if (intercept is null) throw new System.ArgumentNullException(nameof(intercept));
        string Form(BoundNode child)
        {
            var sb = new StringBuilder(256);
            new HirForm(analysis: null, sb, references: null, Intercepted, structural: true).Node(child);
            return sb.ToString();
        }
        bool Intercepted(BoundNode child, StringBuilder sb)
        {
            if (intercept(child, Form) is not { } text) return false;
            sb.Append(text);
            return true;
        }
        return Form(node);
    }

    /// <summary>The structural Logic Hash of <paramref name="node"/> in HIR.</summary>
    internal static ulong HirStructureHash(BoundNode node)
    {
        if (node is null) throw new System.ArgumentNullException(nameof(node));
        return HashText(HirStructureFormOf(node));
    }

    /// <summary>The Logic Hash of the bound module <paramref name="module"/> in typed HIR.</summary>
    internal static ulong HirModuleHash(BoundModule module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        var text = new StringBuilder(256);
        var output = new LogicText(text);
        output.Open("module");
        output.Text(module.Name);
        output.Flag(module.IsExtern);
        output.Texts(module.ImplPaths);
        var form = new HirForm(analysis: null, text, references: null);
        text.Append('[');
        foreach (var import in module.Imports)
            form.Node(import);
        text.Append(']');
        text.Append('[');
        foreach (var declaration in module.Declarations)
            form.Node(declaration);
        text.Append(']');
        output.Close();
        return HashText(text.ToString());
    }

    private static void AddDeclaredType(BoundType? type, HashSet<string> references)
    {
        if (type is null) return;
        if (type.Identity is BoundTypeIdentity.Declared declared) references.Add(declared.ModuleName + "." + declared.Name);
        if (type.Identity is BoundTypeIdentity.Case narrowed) references.Add(narrowed.ModuleName + "." + narrowed.UnionName);
        foreach (var argument in type.TypeArguments) AddDeclaredType(argument, references);
    }
}
