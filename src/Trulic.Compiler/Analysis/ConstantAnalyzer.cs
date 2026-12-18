using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis;

/// <summary>Gives each module constant its one value at build time, or says at the constant why it has none. A cycle
/// through other constants and the functions they call is <c>TRULIC2210</c>. A capability, host code, an escaping
/// rejection or a failed evaluation is <c>TRULIC2211</c>. A constant that already carries an error is not evaluated.
/// </summary>
internal static class ConstantAnalyzer
{
    public static IReadOnlyList<(string Module, Diagnostic Diagnostic)> Analyze(
        IReadOnlyList<BoundModule> program, IEnumerable<int> targets, Func<string, SourceLocation, SourceLocation, bool> errorWithin)
    {
        var reports = new List<(string, Diagnostic)>();
        var targetList = targets.Where(i => program[i].DeclarationsOf<BoundConstDecl>().Any()).ToList();
        if (targetList.Count == 0)
            return reports;
        var graph = new ConstantGraph(program);
        CoreInterpreter? interpreter = null;
        foreach (var index in targetList)
        {
            var module = program[index];
            var diagnostics = new List<Diagnostic>();
            foreach (var constant in module.DeclarationsOf<BoundConstDecl>())
            {
                if (graph.CycleThrough(module.Name, constant.Name) is { } cycle)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ConstantCycle,
                        $"Constant '{constant.Name}' reads itself: {string.Join(" → ", cycle)}",
                        DiagnosticSeverity.Error, constant.Location)
                    {
                        Help = "a constant's value cannot depend on itself; compute one of them from values that do not read it",
                    });
                foreach (var (at, reason) in graph.StaticRefusals(module, constant))
                    diagnostics.Add(WithoutValue(constant, at, reason));
                if (graph.Blocked(module.Name, constant.Name, (owner, declaration) =>
                        errorWithin(owner.Name, declaration.Location, declaration.Syntax.EndLocation)))
                    continue;
                interpreter ??= new CoreInterpreter(
                    CoreProgram.Build(program), new CoreEvaluationBudget(), CoreBranchSites.None());
                if (Evaluate(interpreter, module.Name, constant) is { } failure)
                    diagnostics.Add(WithoutValue(constant, constant.Value.Location, failure));
            }
            reports.AddRange(diagnostics.Select(diagnostic => (module.Name, diagnostic)));
        }
        return reports;
    }

    private static Diagnostic WithoutValue(BoundConstDecl constant, SourceLocation at, string reason) => new(
        DiagnosticCodes.ConstantWithoutValue,
        $"Constant '{constant.Name}' has no value: {reason}",
        DiagnosticSeverity.Error, at)
    {
        Help = "a constant is one value the build computes from literals, other constants and pure functions",
    };

    /// <summary>Why the build cannot compute <paramref name="constant"/>, or null when it can. The reason names no
    /// value, so a failed build does not disclose a protected one.</summary>
    private static string? Evaluate(CoreInterpreter interpreter, string module, BoundConstDecl constant)
    {
        try
        {
            interpreter.Budget.Reset();
            _ = interpreter.ConstantValue(module, constant.Name);
            return null;
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            for (Exception? cause = failed; cause is not null; cause = cause.InnerException)
                switch (cause)
                {
                    case CoreEvaluationRefusal refusal:
                        return $"the build cannot compute it ({refusal.Reason})";
                    case AliasValidationException check:
                        return $"a value fails a check of its type and rejects {check.RejectionKind}";
                    case DivideByZeroException:
                        return "it divides by zero";
                    case OverflowException:
                        return "a value overflows its type";
                }
            return $"evaluating it fails ({failed.GetType().Name})";
        }
    }

    /// <summary>What each constant and each function reads: the constants and the functions it names.</summary>
    private sealed class ConstantGraph
    {
        private readonly Dictionary<(string Module, string Name), (BoundModule Module, BoundConstDecl Decl)> _constants = new();
        private readonly Dictionary<(string Module, string Name), (BoundModule Module, BoundFunctionDecl Decl)> _functions = new();
        private readonly Dictionary<(bool Constant, string Module, string Name), List<(bool Constant, string Module, string Name)>> _edges = new();

        public ConstantGraph(IReadOnlyList<BoundModule> program)
        {
            foreach (var module in program)
                foreach (var declaration in module.Declarations)
                    switch (declaration)
                    {
                        case BoundConstDecl constant:
                            _constants[(module.Name, constant.Name)] = (module, constant);
                            break;
                        case BoundFunctionDecl function when !function.Synthesized
                            && !_functions.ContainsKey((module.Name, function.Name)):
                            _functions[(module.Name, function.Name)] = (module, function);
                            break;
                    }
        }

        private static IEnumerable<BoundNode> Roots(BoundFunctionDecl function) =>
            function.Checks.SelectMany(check => new BoundNode[] { check.Condition, check.Rejects })
                .Concat(function.Body is null ? [] : [function.Body]);

        private List<(bool Constant, string Module, string Name)> Edges((bool Constant, string Module, string Name) node)
        {
            if (_edges.TryGetValue(node, out var known))
                return known;
            var edges = new List<(bool, string, string)>();
            IEnumerable<BoundNode> roots = node.Constant
                ? _constants.TryGetValue((node.Module, node.Name), out var constant) ? [constant.Decl.Value] : []
                : _functions.TryGetValue((node.Module, node.Name), out var function) ? Roots(function.Decl) : [];
            foreach (var root in roots)
                foreach (var read in HirWalk.DescendantsAndSelf(root))
                    if (Named(read) is { } named && !edges.Contains(named))
                        edges.Add(named);
            return _edges[node] = edges;
        }

        private (bool Constant, string Module, string Name)? Named(BoundNode node) => node switch
        {
            BoundConstReference { Symbol: BoundDeclarationSymbol read } => (true, read.Module, read.Name),
            BoundCall { Target: BoundDeclarationSymbol called } when _functions.ContainsKey((called.Module, called.Name)) =>
                (false, called.Module, called.Name),
            BoundFunctionReference { Symbol: BoundDeclarationSymbol named } when _functions.ContainsKey((named.Module, named.Name)) =>
                (false, named.Module, named.Name),
            _ => null,
        };

        /// <summary>The shortest path from the constant back to itself, as names, or null when it reads no cycle.</summary>
        public List<string>? CycleThrough(string module, string name)
        {
            var start = (true, module, name);
            var previous = new Dictionary<(bool, string, string), (bool, string, string)>();
            var queue = new Queue<(bool Constant, string Module, string Name)>();
            queue.Enqueue(start);
            var seen = new HashSet<(bool, string, string)> { start };
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var next in Edges(current))
                {
                    if (next == start)
                    {
                        var path = new List<string> { Spell(next, module) };
                        for (var at = current; at != start; at = previous[at])
                            path.Add(Spell(at, module));
                        path.Add(Spell(start, module));
                        path.Reverse();
                        return path;
                    }
                    if (seen.Add(next))
                    {
                        previous[next] = current;
                        queue.Enqueue(next);
                    }
                }
            }
            return null;
        }

        /// <summary>Whether the constant, or a declaration it reads, is in a cycle, has a reason to have no value that
        /// the code shows, or already carries an error: the build then evaluates none of them, and each reports its own
        /// reason.</summary>
        public bool Blocked(string module, string name, Func<BoundModule, BoundDecl, bool> broken)
        {
            var start = (true, module, name);
            var reached = new HashSet<(bool, string, string)> { start };
            var pending = new Stack<(bool Constant, string Module, string Name)>();
            pending.Push(start);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (current.Constant && _constants.TryGetValue((current.Module, current.Name), out var constant)
                    && (CycleThrough(current.Module, current.Name) is not null
                        || StaticRefusals(constant.Module, constant.Decl).Any()
                        || broken(constant.Module, constant.Decl)))
                    return true;
                if (!current.Constant && _functions.TryGetValue((current.Module, current.Name), out var function)
                    && broken(function.Module, function.Decl))
                    return true;
                foreach (var next in Edges(current))
                    if (reached.Add(next))
                        pending.Push(next);
            }
            return false;
        }

        private static string Spell((bool Constant, string Module, string Name) node, string from) =>
            string.Equals(node.Module, from, StringComparison.Ordinal) ? node.Name : $"{node.Module}.{node.Name}";

        /// <summary>Each reason the constant can have no value at build time that the code shows without running it.</summary>
        public IEnumerable<(SourceLocation At, string Reason)> StaticRefusals(BoundModule module, BoundConstDecl constant)
        {
            var handled = new HashSet<BoundNode>();
            foreach (var node in HirWalk.DescendantsAndSelf(constant.Value))
                if (node is BoundMatch { Handled: not null } match && HirBinder.Unwrap(match.Subject) is BoundCall subject)
                    handled.Add(subject);
            foreach (var node in HirWalk.DescendantsAndSelf(constant.Value))
            {
                if (node is BoundCapabilityReference capability)
                    yield return (capability.Location, $"it reads the capability '{capability.Name}'");
                if (node is BoundCall { Target: BoundDeclarationSymbol called } call
                    && _functions.TryGetValue((called.Module, called.Name), out var callee)
                    && !handled.Contains(call)
                    && !callee.Decl.IsExtern && callee.Decl.EffectiveRejects is not null)
                    yield return (call.Location,
                        $"a rejection of '{called.Name}' ({callee.Decl.RejectsName}) escapes it; handle it with `match`");
            }

            // What the value reaches through the functions it calls.
            var reached = new HashSet<(bool, string, string)>();
            var pending = new Stack<(bool Constant, string Module, string Name)>();
            pending.Push((true, module.Name, constant.Name));
            while (pending.Count > 0)
            {
                foreach (var next in Edges(pending.Pop()))
                {
                    if (!reached.Add(next))
                        continue;
                    if (!next.Constant && _functions.TryGetValue((next.Module, next.Name), out var function))
                    {
                        if (function.Decl.IsExtern)
                        {
                            yield return (constant.Value.Location,
                                $"it calls host code: '{Spell(next, module.Name)}' is an extern function, and the build runs no host code");
                            continue;
                        }
                        if (function.Decl.Kind == FunctionKind.Contextual)
                        {
                            yield return (constant.Value.Location,
                                $"it calls the contextual function '{Spell(next, module.Name)}', which reads a capability");
                            continue;
                        }
                    }
                    pending.Push(next);
                }
            }
        }
    }
}
