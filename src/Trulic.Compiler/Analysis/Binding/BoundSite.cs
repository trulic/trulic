using System.Collections.Generic;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>A node of an expression root with what the scope walk to it establishes: the names in scope with their
/// types, the conditions that hold on the path, and the values of the <c>let</c>s and binders above it.</summary>
internal readonly record struct BoundSite(
    SyntaxView Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, WrittenType> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    IReadOnlyList<PathGuard> Guards,
    IReadOnlyDictionary<string, SyntaxView> Lets,
    IReadOnlyDictionary<string, SyntaxView> BindingInitializers,
    SyntaxView Root,
    ISet<string> Binders,
    ISet<string> UntypedCallbacks,
    bool UnrecordedCondition = false)
{
    public bool InLambda => Node.Node.FirstAncestor(SyntaxKind.LambdaExpression) is not null;
}
