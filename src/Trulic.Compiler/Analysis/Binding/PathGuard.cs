using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct PathGuard(
    AstNode Node,
    bool Negated,
    string? SubjectVar = null,
    AstNode? CompanionGuard = null,
    IReadOnlyList<(string Var, AstNode Pattern)>? RowPatterns = null);
