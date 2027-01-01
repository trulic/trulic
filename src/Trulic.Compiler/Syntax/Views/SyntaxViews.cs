using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>Creates the view of each kind, and says which kinds hold a value.</summary>
internal static class SyntaxViews
{
    public static SyntaxView? Create(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.Module => new ModuleSyntax(node),
        SyntaxKind.Import => new ImportSyntax(node),
        SyntaxKind.DecisionDefinition => new DecisionDefinitionSyntax(node),
        SyntaxKind.DecisionMarker => new DecisionMarkerSyntax(node),
        SyntaxKind.DecisionField => new DecisionFieldSyntax(node),
        SyntaxKind.DecisionGroup => new DecisionGroupSyntax(node),
        SyntaxKind.Rationale => new RationaleSyntax(node),
        SyntaxKind.DocComment => new DocCommentSyntax(node),

        SyntaxKind.TypeAliasDeclaration => new TypeAliasDeclarationSyntax(node),
        SyntaxKind.TraitDeclaration => new TraitDeclarationSyntax(node),
        SyntaxKind.UnionDeclaration => new UnionDeclarationSyntax(node),
        SyntaxKind.EnumDeclaration => new EnumDeclarationSyntax(node),
        SyntaxKind.ErrorDeclaration => new ErrorDeclarationSyntax(node),
        SyntaxKind.ShapeDeclaration => new ShapeDeclarationSyntax(node),
        SyntaxKind.EntityDeclaration => new EntityDeclarationSyntax(node),
        SyntaxKind.FunctionDeclaration => new FunctionDeclarationSyntax(node),
        SyntaxKind.TagDeclaration => new TagDeclarationSyntax(node),
        SyntaxKind.ProjectionDeclaration => new ProjectionDeclarationSyntax(node),
        SyntaxKind.ConstDeclaration => new ConstDeclarationSyntax(node),

        SyntaxKind.TagApplication => new TagApplicationSyntax(node),
        SyntaxKind.TypeReference => new TypeReferenceSyntax(node),
        SyntaxKind.FieldDeclaration => new FieldDeclarationSyntax(node),
        SyntaxKind.CheckClause => new CheckClauseSyntax(node),
        SyntaxKind.ExampleBlock => new ExampleBlockSyntax(node),
        SyntaxKind.ImplementBlock => new ImplementBlockSyntax(node),
        SyntaxKind.FieldAliasMapping => new FieldAliasMappingSyntax(node),
        SyntaxKind.UnionVariant => new UnionVariantSyntax(node),
        SyntaxKind.EnumMember => new EnumMemberSyntax(node),
        SyntaxKind.Parameter => new ParameterSyntax(node),
        SyntaxKind.WhenHandler => new WhenHandlerSyntax(node),

        SyntaxKind.VerifyBlock => new VerifyBlockSyntax(node),
        SyntaxKind.VerifyForallBlock => new ForallBlockSyntax(node),
        SyntaxKind.ForallBinding => new ForallBindingSyntax(node),
        SyntaxKind.VerifyRow => new VerifyRowSyntax(node),
        SyntaxKind.VerifyFactSequence => new VerifyFactSequenceSyntax(node),
        SyntaxKind.EqualsExpectation or SyntaxKind.IsExpectation or SyntaxKind.IsNotExpectation
            or SyntaxKind.IsPatternExpectation or SyntaxKind.ComparisonExpectation
            or SyntaxKind.RejectsExpectation or SyntaxKind.AssertExpectation => new VerifyExpectationSyntax(node),
        SyntaxKind.FieldExpectation => new FieldExpectationSyntax(node),
        SyntaxKind.NestedFieldExpectation => new NestedFieldExpectationSyntax(node),
        SyntaxKind.FieldComparisonExpectation => new FieldComparisonExpectationSyntax(node),

        SyntaxKind.TransitionsBlock => new TransitionsBlockSyntax(node),
        SyntaxKind.Transition => new TransitionSyntax(node),
        SyntaxKind.Fact => new FactSyntax(node),
        SyntaxKind.FactGroup => new FactGroupSyntax(node),
        SyntaxKind.TransitionArrow or SyntaxKind.TransitionClauses => new TransitionArrowSyntax(node),
        SyntaxKind.NeverClaim => new NeverClaimSyntax(node),

        SyntaxKind.Block => new BlockSyntax(node),
        SyntaxKind.LetStatement => new LetStatementSyntax(node),
        SyntaxKind.ReturnStatement => new ReturnStatementSyntax(node),
        SyntaxKind.RejectStatement => new RejectStatementSyntax(node),
        SyntaxKind.EmitStatement => new EmitStatementSyntax(node),
        SyntaxKind.ExpressionStatement => new ExpressionStatementSyntax(node),
        SyntaxKind.IfStatement => new IfStatementSyntax(node),

        SyntaxKind.LiteralExpression => new LiteralExpressionSyntax(node),
        SyntaxKind.NameExpression or SyntaxKind.HistoryState => new NameExpressionSyntax(node),
        SyntaxKind.QualifiedNameExpression => new QualifiedNameExpressionSyntax(node),
        SyntaxKind.ItExpression => new ItExpressionSyntax(node),
        SyntaxKind.ParenthesizedExpression => new ParenthesizedExpressionSyntax(node),
        SyntaxKind.UnaryExpression => new UnaryExpressionSyntax(node),
        SyntaxKind.BinaryExpression => new BinaryExpressionSyntax(node),
        SyntaxKind.RoundedExpression => new RoundedExpressionSyntax(node),
        SyntaxKind.WithExpression => new WithExpressionSyntax(node),
        SyntaxKind.MemberAccessExpression => new MemberAccessExpressionSyntax(node),
        SyntaxKind.IndexExpression => new IndexExpressionSyntax(node),
        SyntaxKind.CallExpression => new CallExpressionSyntax(node),
        SyntaxKind.LambdaExpression => new LambdaExpressionSyntax(node),
        SyntaxKind.SomeExpression => new SomeExpressionSyntax(node),
        SyntaxKind.NoneExpression => new NoneExpressionSyntax(node),
        SyntaxKind.ListExpression => new ListExpressionSyntax(node),
        SyntaxKind.SetExpression => new SetExpressionSyntax(node),
        SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression => new ConstructExpressionSyntax(node),
        SyntaxKind.FieldAssignment or SyntaxKind.FieldPattern or SyntaxKind.MapEntry
            or SyntaxKind.VerifyLabeledInput => new FieldAssignmentSyntax(node),
        SyntaxKind.IndexedFieldAssignment => new IndexedFieldAssignmentSyntax(node),
        SyntaxKind.PathSegment => new PathSegmentSyntax(node),
        SyntaxKind.TernaryExpression => new TernaryExpressionSyntax(node),
        SyntaxKind.MatchExpression => new MatchExpressionSyntax(node),
        SyntaxKind.MatchArm => new MatchArmSyntax(node),
        SyntaxKind.TableExpression => new TableExpressionSyntax(node),
        SyntaxKind.TableRow => new TableRowSyntax(node),

        SyntaxKind.WildcardPattern => new WildcardPatternSyntax(node),
        SyntaxKind.NamePattern => new NamePatternSyntax(node),
        SyntaxKind.CasePattern => new CasePatternSyntax(node),
        SyntaxKind.CasePayloadPattern => new CasePayloadPatternSyntax(node),
        SyntaxKind.BoundCasePattern => new BoundCasePatternSyntax(node),
        SyntaxKind.RecordPattern => new RecordPatternSyntax(node),
        SyntaxKind.TypeCasePattern => new TypeCasePatternSyntax(node),
        SyntaxKind.LiteralPattern => new LiteralPatternSyntax(node),
        SyntaxKind.ComparisonPattern => new ComparisonPatternSyntax(node),
        SyntaxKind.SomePattern => new SomePatternSyntax(node),
        SyntaxKind.NonePattern => new NonePatternSyntax(node),
        SyntaxKind.BinaryPattern => new BinaryPatternSyntax(node),
        SyntaxKind.UnaryPattern => new UnaryPatternSyntax(node),
        SyntaxKind.ParenthesizedPattern => new ParenthesizedPatternSyntax(node),
        SyntaxKind.ListPattern => new ListPatternSyntax(node),
        SyntaxKind.MemberAccessPattern => new MemberAccessPatternSyntax(node),
        _ => null,
    };

    /// <summary>Whether a node of <paramref name="kind"/> is an expression or a pattern.</summary>
    public static bool IsValue(SyntaxKind kind) => kind switch
    {
        SyntaxKind.LiteralExpression or SyntaxKind.NameExpression or SyntaxKind.HistoryState or SyntaxKind.QualifiedNameExpression
            or SyntaxKind.ItExpression or SyntaxKind.ParenthesizedExpression or SyntaxKind.UnaryExpression
            or SyntaxKind.BinaryExpression or SyntaxKind.RoundedExpression or SyntaxKind.WithExpression
            or SyntaxKind.MemberAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.CallExpression
            or SyntaxKind.LambdaExpression or SyntaxKind.SomeExpression or SyntaxKind.NoneExpression
            or SyntaxKind.ListExpression or SyntaxKind.SetExpression or SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression
            or SyntaxKind.TernaryExpression or SyntaxKind.MatchExpression or SyntaxKind.TableExpression => true,
        SyntaxKind.WildcardPattern or SyntaxKind.NamePattern or SyntaxKind.CasePattern or SyntaxKind.CasePayloadPattern
            or SyntaxKind.BoundCasePattern or SyntaxKind.RecordPattern or SyntaxKind.TypeCasePattern
            or SyntaxKind.LiteralPattern or SyntaxKind.ComparisonPattern or SyntaxKind.SomePattern
            or SyntaxKind.NonePattern or SyntaxKind.BinaryPattern or SyntaxKind.UnaryPattern
            or SyntaxKind.ParenthesizedPattern or SyntaxKind.ListPattern or SyntaxKind.MemberAccessPattern => true,
        _ => false,
    };
}
