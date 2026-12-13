using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Syntax.Tree;

/// <summary>The syntax kinds each Ast node type is written as. An Ast node that the map finds at no node of
/// these kinds has no syntax of its own, so <see cref="AstSyntaxMap"/> marks it desugared.</summary>
internal static class AstSyntaxKinds
{
    private static readonly Dictionary<Type, SyntaxKind[]> Kinds = new()
    {
        [typeof(ModuleDecl)] = [SyntaxKind.Module],
        [typeof(ImportDecl)] = [SyntaxKind.Import],
        [typeof(RationaleBlock)] = [SyntaxKind.Rationale],
        [typeof(DocComment)] = [SyntaxKind.DocComment],
        [typeof(TypeAliasDecl)] = [SyntaxKind.TypeAliasDeclaration],
        [typeof(ShapeDecl)] = [SyntaxKind.ShapeDeclaration],
        [typeof(EntityDecl)] = [SyntaxKind.EntityDeclaration],
        [typeof(UnionDecl)] = [SyntaxKind.UnionDeclaration],
        [typeof(UnionVariant)] = [SyntaxKind.UnionVariant],
        [typeof(ErrorDecl)] = [SyntaxKind.ErrorDeclaration],
        [typeof(EnumDecl)] = [SyntaxKind.EnumDeclaration],
        [typeof(EnumMember)] = [SyntaxKind.EnumMember],
        [typeof(TraitDecl)] = [SyntaxKind.TraitDeclaration],
        [typeof(FieldDecl)] = [SyntaxKind.FieldDeclaration],
        [typeof(ParamDecl)] = [SyntaxKind.Parameter],
        [typeof(FunctionDecl)] = [SyntaxKind.FunctionDeclaration],
        [typeof(TagDecl)] = [SyntaxKind.TagDeclaration],
        [typeof(TagApplication)] = [SyntaxKind.TagApplication],
        [typeof(TransitionsBlock)] = [SyntaxKind.TransitionsBlock],
        [typeof(HandlesGroup)] = [SyntaxKind.FactGroup],
        [typeof(TransitionEntry)] = [SyntaxKind.Transition, SyntaxKind.Fact],
        [typeof(TransitionArrow)] = [SyntaxKind.TransitionArrow, SyntaxKind.TransitionClauses],
        [typeof(NeverTransitionEntry)] = [SyntaxKind.NeverClaim],
        [typeof(ExampleBlock)] = [SyntaxKind.ExampleBlock],
        [typeof(VerifyBlock)] = [SyntaxKind.VerifyBlock],
        [typeof(VerifyAssertion)] = [SyntaxKind.VerifyRow],
        [typeof(VerifyExpectation)] =
        [
            SyntaxKind.EqualsExpectation, SyntaxKind.IsExpectation, SyntaxKind.IsNotExpectation,
            SyntaxKind.IsPatternExpectation, SyntaxKind.ComparisonExpectation, SyntaxKind.RejectsExpectation,
        ],
        [typeof(VerifyPatternItem)] = [SyntaxKind.FieldExpectation],
        [typeof(ForallBlock)] = [SyntaxKind.VerifyForallBlock],
        [typeof(ForallBinding)] = [SyntaxKind.ForallBinding],
        [typeof(CheckClause)] = [SyntaxKind.CheckClause],
        [typeof(ImplementBlock)] = [SyntaxKind.ImplementBlock],
        [typeof(FieldAliasMapping)] = [SyntaxKind.FieldAliasMapping],
        [typeof(ProjectionDecl)] = [SyntaxKind.ProjectionDeclaration],
        [typeof(WhenHandler)] = [SyntaxKind.WhenHandler],
        [typeof(TypeRef)] = [SyntaxKind.TypeReference],
        [typeof(LetStatement)] = [SyntaxKind.LetStatement],
        [typeof(ReturnStatement)] = [SyntaxKind.ReturnStatement],
        [typeof(RejectStatement)] = [SyntaxKind.RejectStatement],
        [typeof(EmitStatement)] = [SyntaxKind.EmitStatement],
        [typeof(IfStatement)] = [SyntaxKind.IfStatement],
        [typeof(ExprStatement)] = [SyntaxKind.ExpressionStatement],
        [typeof(Block)] = [SyntaxKind.Block],
        [typeof(LiteralExpr)] = [SyntaxKind.LiteralExpression, SyntaxKind.LiteralPattern],
        [typeof(IdentifierExpr)] =
            [SyntaxKind.NameExpression, SyntaxKind.NamePattern, SyntaxKind.CasePattern, SyntaxKind.WildcardPattern],
        [typeof(QualifiedIdentifierExpr)] = [SyntaxKind.QualifiedNameExpression, SyntaxKind.CasePattern],
        [typeof(ItExpr)] = [SyntaxKind.ItExpression],
        [typeof(BinaryExpr)] = [SyntaxKind.BinaryExpression, SyntaxKind.BinaryPattern, SyntaxKind.ComparisonPattern],
        [typeof(UnaryExpr)] = [SyntaxKind.UnaryExpression, SyntaxKind.UnaryPattern],
        [typeof(CallExpr)] = [SyntaxKind.CallExpression, SyntaxKind.CasePayloadPattern],
        [typeof(MemberAccessExpr)] = [SyntaxKind.MemberAccessExpression, SyntaxKind.MemberAccessPattern],
        [typeof(IndexExpr)] = [SyntaxKind.IndexExpression],
        [typeof(FieldAssignment)] =
            [SyntaxKind.FieldAssignment, SyntaxKind.FieldPattern, SyntaxKind.MapEntry, SyntaxKind.VerifyLabeledInput],
        [typeof(PathSegment)] = [SyntaxKind.PathSegment],
        [typeof(IndexedFieldAssignment)] = [SyntaxKind.IndexedFieldAssignment],
        [typeof(WithExpr)] = [SyntaxKind.WithExpression],
        [typeof(MatchExpr)] = [SyntaxKind.MatchExpression],
        [typeof(MatchArm)] = [SyntaxKind.MatchArm],
        [typeof(TableExpr)] = [SyntaxKind.TableExpression],
        [typeof(TableRow)] = [SyntaxKind.TableRow],
        [typeof(ConstructExpr)] =
            [SyntaxKind.ConstructExpression, SyntaxKind.BareConstructExpression, SyntaxKind.RecordPattern],
        [typeof(SomeExpr)] = [SyntaxKind.SomeExpression, SyntaxKind.SomePattern],
        [typeof(NoneExpr)] = [SyntaxKind.NoneExpression, SyntaxKind.NonePattern],
        [typeof(BindingPattern)] = [SyntaxKind.BoundCasePattern],
        [typeof(TypeCasePattern)] = [SyntaxKind.TypeCasePattern],
        [typeof(IfExpr)] = [SyntaxKind.IfExpression],
        [typeof(ListExpr)] = [SyntaxKind.ListExpression, SyntaxKind.ListPattern, SyntaxKind.VerifyFactSequence],
        [typeof(LambdaExpr)] = [SyntaxKind.LambdaExpression],
        [typeof(RoundedExpr)] = [SyntaxKind.RoundedExpression],
    };

    /// <summary>The kinds an Ast node of <paramref name="type"/> is written as; empty for a type the table
    /// does not name.</summary>
    public static IReadOnlyList<SyntaxKind> Of(Type type) => Kinds.TryGetValue(type, out var kinds) ? kinds : [];

    public static bool Allows(AstNode node, SyntaxKind kind) =>
        Kinds.TryGetValue(node.GetType(), out var kinds) && Array.IndexOf(kinds, kind) >= 0;
}
