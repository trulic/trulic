using System;
using System.Collections.Generic;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    /// <summary>The logic of written syntax with no typing, written as text: the form <see cref="NodeHash"/> and
    /// <see cref="NormalForm(AstNode)"/> read. It leaves out spans, doc comments, <c>because</c> and rationale text,
    /// <c>fulfills</c> links, visibility, and spellings that carry no meaning, such as a trailing comma or an <c>else if</c>. A
    /// declaration's <c>verify</c>, <c>forall</c> and <c>example</c> blocks are written only when
    /// <c>specification</c> is set; a block given as the root is always written.</summary>
    private sealed class SyntaxForm
    {
        private readonly LogicText _out;
        private readonly bool _specification;
        private readonly Func<AstNode, StringBuilder, bool>? _intercepted;
        private readonly Action<AstNode>? _visit;
        private readonly ClaimRows? _claim;

        /// <param name="intercepted">Writes a node in place of the form when it returns true.</param>
        /// <param name="visit">Called once for each node the form writes, the root included.</param>
        /// <param name="claim">Writes each application of <c>it</c> it holds as a call of the function under test.</param>
        internal SyntaxForm(
            StringBuilder text, bool specification,
            Func<AstNode, StringBuilder, bool>? intercepted = null, Action<AstNode>? visit = null,
            ClaimRows? claim = null)
        {
            _out = new LogicText(text);
            _specification = specification;
            _intercepted = intercepted;
            _visit = visit;
            _claim = claim;
        }

        internal void Node(AstNode? node)
        {
            if (node is null)
            {
                _out.Absent();
                return;
            }
            if (_intercepted is not null && _intercepted(node, _out.Builder))
                return;
            _visit?.Invoke(node);
            switch (node)
            {
                case ModuleDecl module:
                    _out.Open("module");
                    _out.Text(module.Name);
                    _out.Flag(module.IsExtern);
                    _out.Texts(module.ImplPaths);
                    Nodes(module.Imports);
                    Nodes(module.Declarations);
                    break;
                case ImportDecl import:
                    _out.Open("import");
                    _out.Text(import.ModulePath);
                    _out.Text(import.Alias);
                    _out.Texts(import.TypeList);
                    break;
                case RationaleBlock:
                    _out.Open("rationale");
                    break;
                case DocComment:
                    _out.Open("doc");
                    break;
                case TypeAliasDecl alias:
                    _out.Open("alias");
                    _out.Text(alias.Name);
                    Node(alias.BaseType);
                    Nodes(alias.Checks);
                    Specification(alias.VerifyBlocks);
                    break;
                case ShapeDecl shape:
                    _out.Open("shape");
                    _out.Text(shape.Name);
                    _out.Texts(shape.TypeParams);
                    Nodes(shape.TraitImpls);
                    Nodes(shape.Fields);
                    Nodes(shape.Checks);
                    Node(shape.Transitions);
                    Nodes(shape.Tags);
                    Nodes(shape.ImplementBlocks);
                    Specification(shape.Examples);
                    break;
                case EntityDecl entity:
                    _out.Open("entity");
                    _out.Text(entity.Name);
                    _out.Texts(entity.TypeParams);
                    Nodes(entity.TraitImpls);
                    Nodes(entity.Fields);
                    Nodes(entity.Checks);
                    Node(entity.Transitions);
                    Nodes(entity.Tags);
                    Nodes(entity.ImplementBlocks);
                    _out.Texts(entity.ExplicitIdentityFields);
                    Specification(entity.Examples);
                    break;
                case UnionDecl union:
                    _out.Open("union");
                    _out.Text(union.Name);
                    _out.Texts(union.TypeParams);
                    Nodes(union.Variants);
                    Nodes(union.TypeCases);
                    Node(union.Transitions);
                    break;
                case UnionVariant variant:
                    _out.Open("variant");
                    _out.Text(variant.Name);
                    Nodes(variant.Fields);
                    break;
                case ErrorDecl error:
                    _out.Open("error");
                    _out.Text(error.Name);
                    Nodes(error.Variants);
                    break;
                case EnumDecl @enum:
                    _out.Open("enum");
                    _out.Text(@enum.Name);
                    Nodes(@enum.Members);
                    break;
                case EnumMember member:
                    _out.Open("member");
                    _out.Text(member.Name);
                    _out.Number(member.Discriminant);
                    _out.Text(member.Alias);
                    break;
                case TraitDecl trait:
                    _out.Open("trait");
                    _out.Text(trait.Name);
                    Nodes(trait.Fields);
                    break;
                case FieldDecl field:
                    _out.Open("field");
                    _out.Text(field.Name);
                    Node(field.Type);
                    Nodes(field.Tags);
                    Node(field.Default);
                    break;
                case ParamDecl parameter:
                    _out.Open("parameter");
                    _out.Text(parameter.Name);
                    Node(parameter.Type);
                    Nodes(parameter.Tags);
                    break;
                case FunctionDecl function:
                    _out.Open("function");
                    _out.Text(function.Name);
                    _out.Number((long)function.Kind);
                    Nodes(function.Params);
                    Node(function.ReturnType);
                    Nodes(function.ReturnTags);
                    Node(function.Rejects);
                    Nodes(function.MoreRejects);
                    _out.Texts(function.Capabilities);
                    Nodes(function.Checks);
                    Node(function.Body);
                    Specification(function.VerifyBlocks);
                    Specification(function.ForallBlocks);
                    break;
                case TagDecl tag:
                    _out.Open("tagdecl");
                    _out.Text(tag.Name);
                    _out.Flag(tag.Propagates);
                    _out.Texts(tag.Blocks);
                    Nodes(tag.Fields);
                    break;
                case TagApplication tag:
                    _out.Open("tag");
                    _out.Text(tag.Name);
                    Nodes(tag.Args);
                    break;
                case TransitionsBlock transitions:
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
                    _out.Text(transitions.LentErrorUnion);
                    _out.Text(transitions.LentErrorModule);
                    Specification(transitions.VerifyBlocks);
                    Specification(transitions.ForallBlocks);
                    break;
                case HandlesGroup handles:
                    _out.Open("handles");
                    Node(handles.Union);
                    Nodes(handles.Facts);
                    break;
                case TransitionEntry entry:
                    _out.Open("entry");
                    _out.Text(entry.Name);
                    Nodes(entry.Params);
                    Nodes(entry.Arrows);
                    _out.Flag(entry.EmptyParens);
                    Node(entry.OtherwiseRejects);
                    Node(entry.Clauses);
                    _out.Text(entry.Binding);
                    Node(entry.HeadPattern);
                    _out.Number(entry.LentFrom);
                    break;
                case TransitionArrow arrow:
                    _out.Open("arrow");
                    _out.Texts(arrow.SourceVariants);
                    OptionalNodes(arrow.SourcePatterns);
                    Node(arrow.TargetVariant);
                    Node(arrow.Guard);
                    Nodes(arrow.Checks);
                    Nodes(arrow.WithUpdates);
                    _out.Flag(arrow.FromInit);
                    _out.Flag(arrow.FromAny);
                    _out.Flag(arrow.TargetOmitted);
                    _out.Flag(arrow.EmptyWith);
                    _out.Flag(arrow.Inherited);
                    _out.Flag(arrow.ClauseCopy);
                    break;
                case NeverTransitionEntry never:
                    _out.Open("never");
                    _out.Texts(never.SourceVariants);
                    _out.Text(never.TargetVariant);
                    _out.Flag(never.Ever);
                    _out.Flag(never.FromInit);
                    _out.Flag(never.RetiredKeyword);
                    break;
                case ExampleBlock example:
                    _out.Open("example");
                    _out.Text(example.Name);
                    Node(example.Type);
                    Nodes(example.Assignments);
                    break;
                case VerifyBlock verify:
                    _out.Open("verify");
                    _out.Text(verify.Name);
                    Nodes(verify.Assertions);
                    break;
                case VerifyAssertion row:
                    _out.Open("row");
                    Nodes(row.Inputs);
                    Node(row.Expected);
                    _out.Flag(row.SubjectExplicit);
                    _out.Flag(row.StartsFromState);
                    break;
                case VerifyExpectation expectation:
                    _out.Open("expect");
                    Node(expectation.EqualityValue);
                    _out.Text(expectation.ComparisonOp);
                    OptionalNodes(expectation.PatternItems);
                    Node(expectation.RejectsValue);
                    OptionalNodes(expectation.EmitsValues);
                    OptionalNodes(expectation.TaggedWith);
                    _out.Flag(expectation.NotTagged);
                    break;
                case VerifyPatternItem item:
                    _out.Open("item");
                    Node(item.Field);
                    Node(item.Predicate);
                    _out.Flag(item.ColonBound);
                    _out.Texts(item.BoundPath);
                    break;
                case ForallBlock forall:
                    _out.Open("forall");
                    _out.Text(forall.Name);
                    Nodes(forall.Bindings);
                    Node(forall.Where);
                    Nodes(forall.Assertions);
                    break;
                case ForallBinding binding:
                    _out.Open("binding");
                    _out.Text(binding.Name);
                    Node(binding.Type);
                    break;
                case CheckClause check:
                    _out.Open("check");
                    _out.Text(check.Label);
                    Node(check.Condition);
                    Node(check.RejectsExpr);
                    break;
                case ImplementBlock implement:
                    _out.Open("implements");
                    _out.Text(implement.TraitName);
                    Nodes(implement.Mappings);
                    break;
                case FieldAliasMapping mapping:
                    _out.Open("mapping");
                    _out.Text(mapping.TraitField);
                    _out.Texts(mapping.SourcePath);
                    break;
                case ProjectionDecl projection:
                    _out.Open("projection");
                    _out.Text(projection.Name);
                    Node(projection.EventUnion);
                    Node(projection.Rejects);
                    Node(projection.InitBlock);
                    Nodes(projection.Handlers);
                    Specification(projection.VerifyBlocks);
                    break;
                case WhenHandler handler:
                    _out.Open("when");
                    _out.Text(handler.EventVariantName);
                    _out.Text(handler.BindingName);
                    Node(handler.Body);
                    break;
                case LiteralExpr literal:
                    _out.Open("literal");
                    _out.Number((long)literal.Kind);
                    _out.Text(literal.RawValue);
                    break;
                case IdentifierExpr identifier:
                    _out.Open("id");
                    _out.Text(identifier.Name);
                    break;
                case QualifiedIdentifierExpr path:
                    _out.Open("path");
                    _out.Texts(path.Parts);
                    Nodes(path.HeadTypeArguments);
                    break;
                case ItExpr or CallExpr when _claim is not null && _claim.Applies(node):
                    _out.Open("call");
                    _out.Open("id");
                    _out.Text(_claim.Subject);
                    _out.Close();
                    Nodes(node is CallExpr application ? application.Arguments : Array.Empty<AstNode>());
                    break;
                case ItExpr:
                    _out.Open("it");
                    break;
                case BinaryExpr binary:
                    _out.Open("binary");
                    Node(binary.Left);
                    _out.Text(binary.Operator);
                    Node(binary.Right);
                    break;
                case UnaryExpr unary:
                    _out.Open("unary");
                    _out.Text(unary.Operator);
                    Node(unary.Operand);
                    break;
                case CallExpr call:
                    _out.Open("call");
                    Node(call.Target);
                    Nodes(call.Arguments);
                    break;
                case MemberAccessExpr member:
                    _out.Open("member");
                    Node(member.Object);
                    _out.Text(member.MemberName);
                    break;
                case IndexExpr index:
                    _out.Open("index");
                    Node(index.Collection);
                    Node(index.Index);
                    break;
                case FieldAssignment assignment:
                    _out.Open("assign");
                    _out.Texts(assignment.Path);
                    Node(assignment.Key);
                    Node(assignment.Value);
                    break;
                case PathSegment segment:
                    _out.Open("segment");
                    _out.Text(segment.FieldName);
                    Node(segment.Index);
                    break;
                case IndexedFieldAssignment indexed:
                    _out.Open("update");
                    Nodes(indexed.Segments);
                    Node(indexed.Value);
                    break;
                case WithExpr with:
                    _out.Open("with");
                    Node(with.Base);
                    Nodes(with.Assignments);
                    break;
                case MatchExpr match:
                    _out.Open("match");
                    Node(match.Subject);
                    Nodes(match.Arms);
                    break;
                case MatchArm arm:
                    _out.Open("arm");
                    Node(arm.Pattern);
                    Node(arm.Guard);
                    Node(arm.Body);
                    break;
                case TableExpr table:
                    _out.Open("table");
                    Nodes(table.InputVars);
                    Nodes(table.Rows);
                    break;
                case TableRow row:
                    _out.Open("tablerow");
                    Nodes(row.Patterns);
                    Node(row.Result);
                    break;
                case ConstructExpr construct:
                    _out.Open("construct");
                    Node(construct.Type);
                    Nodes(construct.Assignments);
                    _out.Flag(construct.Bare);
                    break;
                case SomeExpr some:
                    _out.Open("some");
                    Node(some.Value);
                    _out.Flag(some.NoPayload);
                    break;
                case NoneExpr:
                    _out.Open("none");
                    break;
                case BindingPattern binding:
                    _out.Open("as");
                    Node(binding.Case);
                    Node(binding.Name);
                    break;
                case TypeCasePattern typeCase:
                    _out.Open("typecase");
                    Node(typeCase.Type);
                    break;
                case IfExpr conditional:
                    _out.Open("if");
                    Node(conditional.Condition);
                    Node(conditional.ThenBranch);
                    Node(conditional.ElseBranch);
                    break;
                case ListExpr list:
                    _out.Open("list");
                    Nodes(list.Elements);
                    break;
                case LambdaExpr lambda:
                    _out.Open("lambda");
                    _out.Text(lambda.Parameter);
                    Node(lambda.Body);
                    break;
                case RoundedExpr rounded:
                    _out.Open("rounded");
                    Node(rounded.Operand);
                    _out.Text(rounded.RoundingMode);
                    _out.Number(rounded.DecimalPlaces);
                    Node(rounded.Increment);
                    break;
                case LetStatement let:
                    _out.Open("let");
                    _out.Text(let.Name);
                    Node(let.TypeAnnotation);
                    Node(let.Value);
                    break;
                case ReturnStatement @return:
                    _out.Open("return");
                    Node(@return.Value);
                    break;
                case RejectStatement reject:
                    _out.Open("reject");
                    Node(reject.Error);
                    break;
                case EmitStatement emit:
                    _out.Open("emit");
                    Node(emit.Event);
                    break;
                case IfStatement @if:
                    _out.Open("ifstmt");
                    Node(@if.Condition);
                    Node(@if.ThenBlock);
                    Node(@if.ElseBlock);
                    break;
                case ExprStatement statement:
                    _out.Open("stmt");
                    Node(statement.Expression);
                    break;
                case Block block:
                    _out.Open("block");
                    Nodes(block.Statements);
                    Node(block.TrailingExpr);
                    break;
                case TypeRef type:
                    _out.Open("type");
                    _out.Text(type.Name);
                    Nodes(type.TypeArgs);
                    break;
                case BuiltInMarker marker:
                    _out.Open("builtin");
                    _out.Text(marker.TypeName);
                    break;
                default:
                    throw new UnformedNodeException(node);
            }
            _out.Close();
        }

        private void Nodes<T>(IReadOnlyList<T> nodes) where T : AstNode
        {
            _out.Builder.Append('[');
            for (var i = 0; i < nodes.Count; i++)
                Node(nodes[i]);
            _out.Builder.Append(']');
        }

        private void OptionalNodes<T>(IReadOnlyList<T>? nodes) where T : AstNode
        {
            if (nodes is null) _out.Absent();
            else Nodes(nodes);
        }

        private void Specification<T>(IReadOnlyList<T> blocks) where T : AstNode
        {
            if (_specification) Nodes(blocks);
            else _out.Absent();
        }
    }
}
