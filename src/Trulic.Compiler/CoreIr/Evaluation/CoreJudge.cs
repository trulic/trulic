using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>What the build decides about a value before any row runs: whether it is a constant, and whether a
/// constant passes the checks of the declared type it lands in. The Core-IR evaluator decides both, over a program of
/// the declared types alone (<see cref="CoreProgram.OfDeclaredTypes"/>): a value or a check that calls a function, or
/// reads a local, a capability or a field the build does not know, gets no answer, and the landing is the gate's.
/// <para>A judge is safe to share between threads: one judgement runs at a time.</para></summary>
internal sealed class CoreJudge
{
    private static readonly ConditionalWeakTable<ModuleAnalysis, CoreJudge> ByAnalysis = new();

    private readonly object _gate = new();
    private readonly CoreInterpreter _interpreter;
    private readonly CoreProgram _program;
    private readonly IReadOnlyList<ModuleDecl> _modules;
    private readonly Func<ModuleDecl, ModuleAnalysis> _analysisOf;
    private readonly Dictionary<ModuleDecl, BoundModule> _bound = new(CoreInterpreter.ReferenceComparer<ModuleDecl>.Instance);
    private Dictionary<AstNode, string>? _declaringModule;

    private CoreJudge(IReadOnlyList<ModuleDecl> modules, Func<ModuleDecl, ModuleAnalysis> analysisOf)
    {
        _modules = modules;
        _analysisOf = analysisOf;
        _program = CoreProgram.OfDeclaredTypes(modules, Bound);
        _interpreter = new CoreInterpreter(_program, new CoreEvaluationBudget(), CoreBranchSites.None());
    }

    /// <summary>A judge over the modules <paramref name="analyses"/> analyzed, each read through its own analysis.</summary>
    public static CoreJudge Over(ModuleAnalysisSet analyses) => new(analyses.Modules, analyses.For);

    /// <summary>The judge of the modules <paramref name="analysis"/> was built over, read as it reads them.</summary>
    public static CoreJudge For(ModuleAnalysis analysis) =>
        ByAnalysis.GetValue(analysis, static anchor => new(
            [anchor.Module, .. anchor.BuiltOver.Where(module => !ReferenceEquals(module, anchor.Module)
                && !string.Equals(module.Name, anchor.Module.Name, StringComparison.Ordinal))],
            anchor.InModule));

    private BoundModule Bound(ModuleDecl module)
    {
        if (!_bound.TryGetValue(module, out var bound))
            _bound[module] = bound = HirBinder.BindOver(module, _analysisOf(module));
        return bound;
    }

    /// <summary>Whether <paramref name="value"/>, written in <paramref name="module"/>, is a constant: a value the
    /// evaluator computes with nothing in scope and no function to call. <paramref name="constant"/> is that value.</summary>
    public bool TryConstant(AstNode value, ModuleDecl module, out object? constant)
    {
        lock (_gate)
        {
            var found = Decide(() => ConstantOf(value, module), out var result);
            constant = found ? result.Value : null;
            return found && result.Known;
        }
    }

    /// <summary>The first check of <paramref name="alias"/>, declared in <paramref name="declaring"/> or found in the
    /// program, that <paramref name="value"/>, a constant written in <paramref name="module"/>, fails as it lands there;
    /// null when the build cannot decide.</summary>
    public CoreAliasJudgement? Alias(TypeAliasDecl alias, AstNode value, ModuleDecl module, ModuleDecl? declaring = null)
    {
        lock (_gate)
        {
            return Decide(() =>
            {
                var (known, constant, at) = ConstantOf(value, module);
                if (!known)
                    return null;
                return new CoreAliasJudgement(constant, FailedAlias(alias, declaring?.Name, constant, at!));
            }, out var result) ? result : null;
        }
    }

    /// <summary>The first check of <paramref name="alias"/> that <paramref name="constant"/>, a value of the alias's root
    /// base in the evaluator's value model, fails; null when the build cannot decide.</summary>
    public CoreAliasJudgement? Alias(TypeAliasDecl alias, object? constant)
    {
        lock (_gate)
        {
            return Decide(() => new CoreAliasJudgement(constant, FailedAlias(alias, null, constant, Placeholder(alias))), out var result)
                ? result
                : null;
        }
    }

    /// <summary>The first check of the record <paramref name="type"/> that the constant fields of
    /// <paramref name="fields"/>, written in <paramref name="module"/>, fail; null when a check reads a field that is
    /// no constant, or the build cannot decide otherwise.</summary>
    public CoreRecordJudgement? Record(BoundType type, IReadOnlyList<FieldAssignment> fields, ModuleDecl module)
    {
        lock (_gate)
        {
            return Decide(() =>
            {
                var known = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var field in fields)
                    if (field.Path.Count == 1 && ConstantOf(field.Value, module) is { Known: true } constant)
                        known[field.Path[0]] = constant.Value;
                var at = fields.Count > 0 ? Placeholder(fields[0]) : Placeholder(module);
                var programModule = _program.Module(module.Name) ?? throw CoreInterpreter.Refuse("the module has no core IR");
                return new CoreRecordJudgement(_interpreter.FirstFailedRecordCheck(type, known, programModule, at));
            }, out var result) ? result : null;
        }
    }

    /// <summary>The first check of the record <paramref name="declaration"/>, a shape or an entity of a module of the
    /// program, that the constant fields of <paramref name="fields"/> fail, as <see cref="Record(BoundType, IReadOnlyList{FieldAssignment}, ModuleDecl)"/>
    /// judges them.</summary>
    public CoreRecordJudgement? Record(AstNode declaration, IReadOnlyList<FieldAssignment> fields, ModuleDecl module)
    {
        lock (_gate)
        {
            if (!Decide(() => DeclaringModule(declaration), out var declaring))
                return null;
            return Record(TypeOf(declaration, declaring), fields, module);
        }
    }

    /// <summary>The record <paramref name="declaration"/>, a shape or an entity of <paramref name="module"/>, as a
    /// type with no type arguments.</summary>
    public static BoundType TypeOf(AstNode declaration, ModuleDecl module) => TypeOf(declaration, module.Name);

    private static BoundType TypeOf(AstNode declaration, string module) => declaration switch
    {
        ShapeDecl shape => Declared(module, shape.Name),
        EntityDecl entity => Declared(module, entity.Name),
        TypeAliasDecl alias => Declared(module, alias.Name),
        _ => throw new ArgumentException("Expected a shape, an entity or an alias.", nameof(declaration)),
    };

    private static BoundType Declared(string module, string name) =>
        new(TypeRef.Simple(name), new BoundTypeIdentity.Declared(module, name), []);

    private CoreFailedCheck? FailedAlias(TypeAliasDecl alias, string? declaring, object? constant, CoreNode at) =>
        _interpreter.FirstFailedAliasCheck(Declared(declaring ?? DeclaringModule(alias), alias.Name), constant, at, out _);

    private string DeclaringModule(AstNode declaration)
    {
        _declaringModule ??= _modules
            .SelectMany(module => module.Declarations.Select(each => (each, module.Name)))
            .GroupBy(pair => pair.each, CoreInterpreter.ReferenceComparer<AstNode>.Instance)
            .ToDictionary(group => group.Key, group => group.First().Name, CoreInterpreter.ReferenceComparer<AstNode>.Instance);
        return _declaringModule.TryGetValue(declaration, out var name)
            ? name
            : throw CoreInterpreter.Refuse("the declaration belongs to no module of the program");
    }

    private (bool Known, object? Value, CoreExpr? At) ConstantOf(AstNode value, ModuleDecl module)
    {
        var bound = Bound(module).Owning(value);
        if (bound.Expression(value) is not { } expression)
            return (false, null, null);
        var lowered = CoreLowerer.LowerValue(bound, expression);
        var programModule = _program.Module(bound.Name) ?? throw CoreInterpreter.Refuse("the module has no core IR");
        _interpreter.Budget.Reset();
        return (true, _interpreter.Closed(lowered, programModule), lowered);
    }

    private static CoreLiteral Placeholder(AstNode at) => new(CoreOrigin.Of(at), null, LiteralKind.Integer, "0");

    /// <summary>Runs one judgement. A refusal, a fault of the evaluator, an overflow, a value that fails a type it
    /// builds on the way, or a construct the lowering does not take is no answer: the landing is then the gate's, and
    /// nothing the judge cannot decide may stop an analysis.</summary>
    private bool Decide<T>(Func<T> judge, out T result)
    {
        try
        {
            _interpreter.Budget.Reset();
            result = judge();
            return true;
        }
        catch (Exception refused) when (refused is not OperationCanceledException)
        {
            result = default!;
            return false;
        }
    }
}

/// <summary>A constant judged against an alias: the constant, and the first check it fails, if any.</summary>
internal sealed record CoreAliasJudgement(object? Constant, CoreFailedCheck? Failed);

/// <summary>A record judged over its constant fields: the first check they fail, if any.</summary>
internal sealed record CoreRecordJudgement(CoreFailedCheck? Failed);
