using System.Collections.Generic;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct PathGuard(
    SyntaxView Node,
    bool Negated,
    string? SubjectVar = null,
    SyntaxView? CompanionGuard = null,
    IReadOnlyList<(string Var, SyntaxView Pattern)>? RowPatterns = null);
