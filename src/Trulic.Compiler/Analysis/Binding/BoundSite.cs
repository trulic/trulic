using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>A node of an expression root with what the scope walk to it establishes: the names in scope with their
/// types, the conditions that hold on the path, and the values of the <c>let</c>s and binders above it.</summary>
internal readonly record struct BoundSite(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, TypeRef> Types,
    IReadOnlyDictionary<string, BoundType> BoundTypes,
    IReadOnlyList<PathGuard> Guards,
    IReadOnlyDictionary<string, AstNode> Lets,
    IReadOnlyDictionary<string, AstNode> BindingInitializers,
    AstNode Root,
    ISet<string> Binders,
    ISet<string> UntypedCallbacks,
    bool UnrecordedCondition = false);
