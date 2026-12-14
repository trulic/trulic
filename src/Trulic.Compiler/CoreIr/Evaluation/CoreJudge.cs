using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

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

    /// <summary>Whether <paramref name="value"/>, bound in <paramref name="module"/>, is a constant: a value the
    /// evaluator computes with nothing in scope and no function to call. <paramref name="constant"/> is that value.</summary>
    public bool TryConstant(BoundExpr value, BoundModule module, out object? constant)
    {
        lock (_gate)
        {
            var found = Decide(() => ConstantOf(value, module, landed: false), out var result);
            constant = found ? result.Value : null;
            return found && result.Known;
        }
    }

    /// <summary>Whether <paramref name="value"/>, written in <paramref name="module"/>, is a constant: a value the
    /// evaluator computes with nothing in scope and no function to call. <paramref name="constant"/> is that value.</summary>
    public bool TryConstant(AstNode value, ModuleDecl module, out object? constant)
    {
        lock (_gate)
        {
            var found = Decide(() => ConstantOf(value, module, landed: false), out var result);
            constant = found ? result.Value : null;
            return found && result.Known;
        }
    }

    /// <summary>The first check of <paramref name="alias"/>, declared in <paramref name="declaring"/> or found in the
    /// program, that <paramref name="value"/>, a constant bound in <paramref name="module"/>, fails as it lands there;
    /// null when the build cannot decide.</summary>
    public CoreAliasJudgement? Alias(BoundTypeAliasDecl alias, BoundExpr value, BoundModule module, BoundModule? declaring = null)
    {
        lock (_gate)
        {
            return Decide(() =>
            {
                var (known, constant, at) = ConstantOf(value, module, landed: false);
                if (!known)
                    return null;
                return new CoreAliasJudgement(constant, FailedAlias(alias.Name, declaring?.Name ?? DeclaringModule(alias.Syntax), constant, at!));
            }, out var result) ? result : null;
        }
    }

    /// <summary>The first check of <paramref name="alias"/> that <paramref name="constant"/>, a value of the alias's root
    /// base in the evaluator's value model, fails; null when the build cannot decide.</summary>
    public CoreAliasJudgement? Alias(BoundTypeAliasDecl alias, object? constant, BoundModule? declaring = null)
    {
        lock (_gate)
        {
            return Decide(() => new CoreAliasJudgement(constant,
                FailedAlias(alias.Name, declaring?.Name ?? DeclaringModule(alias.Syntax), constant, Placeholder(alias))), out var result)
                ? result
                : null;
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
                var (known, constant, at) = ConstantOf(value, module, landed: false);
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
    /// <paramref name="fields"/>, bound in <paramref name="module"/>, fail; null when a check reads a field that is
    /// no constant, or the build cannot decide otherwise.</summary>
    public CoreRecordJudgement? Record(BoundType type, IReadOnlyList<BoundFieldInit> fields, BoundModule module)
    {
        lock (_gate)
        {
            return Decide(() =>
            {
                var known = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var field in fields)
                    if (field.Path.Length == 1 && Decide(() => ConstantOf(field.Value, module, landed: true), out var constant) && constant.Known)
                        known[field.Path[0]] = constant.Value;
                var at = fields.Count > 0 ? Placeholder(fields[0]) : Placeholder(module.Syntax);
                var programModule = _program.Module(module.Name) ?? throw CoreInterpreter.Refuse("the module has no core IR");
                return new CoreRecordJudgement(_interpreter.FirstFailedRecordCheck(type, known, programModule, at));
            }, out var result) ? result : null;
        }
    }

    /// <summary>The first check of the record <paramref name="declaration"/>, a shape or an entity of a module of the
    /// program, that the constant fields of <paramref name="fields"/> fail, as <see cref="Record(BoundType, IReadOnlyList{BoundFieldInit}, BoundModule)"/>
    /// judges them.</summary>
    public CoreRecordJudgement? Record(BoundRecordDecl declaration, IReadOnlyList<BoundFieldInit> fields, BoundModule module, BoundModule? declaring = null)
    {
        lock (_gate)
        {
            string owner;
            if (declaring is not null)
                owner = declaring.Name;
            else if (!Decide(() => DeclaringModule(declaration.Syntax), out owner))
                return null;
            return Record(TypeOf(declaration, owner), fields, module);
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
                // Each field is a constant on its own: one that is not, or that fails its own type, is unknown, and a
                // check that reads it gives no answer.
                var known = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var field in fields)
                    if (field.Path.Count == 1 && Decide(() => ConstantOf(field.Value, module, landed: true), out var constant) && constant.Known)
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

    /// <summary>The declaration <paramref name="declaration"/>, a shape, an entity or an alias of
    /// <paramref name="module"/>, as a type over its own type parameters.</summary>
    public static BoundType TypeOf(BoundDecl declaration, BoundModule module) => TypeOf(declaration, module.Name);

    private static BoundType TypeOf(BoundDecl declaration, string module) => declaration switch
    {
        BoundRecordDecl record => Declared(module, record.Name, record.TypeParameters),
        BoundTypeAliasDecl alias => Declared(module, alias.Name, []),
        _ => throw new ArgumentException("Expected a shape, an entity or an alias.", nameof(declaration)),
    };

    /// <summary>The declaration <paramref name="declaration"/>, a shape, an entity or an alias of
    /// <paramref name="module"/>, as a type over its own type parameters.</summary>
    public static BoundType TypeOf(AstNode declaration, ModuleDecl module) => TypeOf(declaration, module.Name);

    private static BoundType TypeOf(AstNode declaration, string module) => declaration switch
    {
        ShapeDecl shape => Declared(module, shape.Name, shape.TypeParams),
        EntityDecl entity => Declared(module, entity.Name, entity.TypeParams),
        TypeAliasDecl alias => Declared(module, alias.Name, []),
        _ => throw new ArgumentException("Expected a shape, an entity or an alias.", nameof(declaration)),
    };

    private static BoundType Declared(string module, string name, IReadOnlyList<string> typeParameters) =>
        BoundType.Named(TypeName.Simple(name), new BoundTypeIdentity.Declared(module, name),
            [.. typeParameters.Select(parameter => BoundType.Made(
                parameter, new BoundTypeIdentity.TypeParameter(module, name, parameter), [], new SourceLocation(0, 0)))],
            new SourceLocation(0, 0));

    private CoreFailedCheck? FailedAlias(TypeAliasDecl alias, string? declaring, object? constant, CoreNode at) =>
        FailedAlias(alias.Name, declaring ?? DeclaringModule(alias), constant, at);

    private CoreFailedCheck? FailedAlias(string aliasName, string declaring, object? constant, CoreNode at)
    {
        var module = _program.Module(declaring) ?? throw CoreInterpreter.Refuse("the alias's module has no core IR");
        return _interpreter.FirstFailedAliasCheck(Declared(declaring, aliasName, []), constant, module, at);
    }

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

    /// <summary>The value <paramref name="value"/> gives its slot. A <paramref name="landed"/> value takes every
    /// conversion and landing of its slot, as a record's field does. Otherwise the value stops before the slot's alias
    /// landing, as a value of the alias's base: the judge lands it there itself.</summary>
    private (bool Known, object? Value, CoreExpr? At) ConstantOf(BoundExpr value, BoundModule module, bool landed)
    {
        var bound = value.Synthesized ? module : module.Owning(value.Syntax);
        var expression = value.Synthesized ? value : bound.Slotted(value.Syntax) ?? value;
        return ConstantOfBound(bound, expression, landed);
    }

    private (bool Known, object? Value, CoreExpr? At) ConstantOf(AstNode value, ModuleDecl module, bool landed)
    {
        var bound = Bound(module).Owning(value);
        if (bound.Slotted(value) is not { } expression)
            return (false, null, null);
        return ConstantOfBound(bound, expression, landed);
    }

    private (bool Known, object? Value, CoreExpr? At) ConstantOfBound(BoundModule bound, BoundExpr expression, bool landed)
    {
        var programModule = _program.Module(bound.Name) ?? throw CoreInterpreter.Refuse("the module has no core IR");
        var lowered = CoreLowerer.LowerValue(bound, landed ? expression : BeforeLanding(expression));
        if (!landed && lowered.Type is { } type && programModule.Analysis.ResolveBaseType(type) is { AliasHops: > 0, Base: var root }
            && lowered is CoreListLiteral or CoreMapLiteral or CoreSome or CoreNone or CoreLiteral or CoreLanding { ContainerElements: true })
            lowered = lowered with { Type = root };
        _interpreter.Budget.Reset();
        return (true, _interpreter.Closed(lowered, programModule), lowered);
    }

    /// <summary><paramref name="slotted"/> without the alias landing of its slot: the landings and the conversion up
    /// to an alias come off, and so does a union's type case that the alias enters. Every other conversion stays.</summary>
    private static BoundExpr BeforeLanding(BoundExpr slotted) => slotted switch
    {
        BoundLanding { ContainerElements: false } landing => BeforeLanding(landing.Operand),
        BoundConversion { Conversion: BoundConversionKind.ToAlias } conversion => BeforeLanding(conversion.Operand),
        BoundConversion { Conversion: BoundConversionKind.Path { First: BoundConversionKind.ToAlias, Then: BoundConversionKind.ToCase } } conversion =>
            BeforeLanding(conversion.Operand),
        BoundConversion { Conversion: BoundConversionKind.Path { Then: BoundConversionKind.ToAlias } path } conversion =>
            conversion with { Conversion = path.First },
        _ => slotted,
    };

    private static CoreLiteral Placeholder(BoundNode at) => new(CoreOrigin.Of(at), null, LiteralKind.Integer, "0");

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
