using System;
using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>Applies provably validity-preserving single-expression body mutations directly to the baseline's typed HIR
/// and lowered CoreIR without re-running full incremental typing, binding, analysis, or lowering.</summary>
internal static class CoreMutationPatcher
{
    private enum PatchKind
    {
        None,
        BooleanFlip,
        VariantRename,
        BinaryOperator,
        NegationRemoval,
    }

    internal static bool TryPatch(
        BoundModule baselineHir,
        CoreProgramFunction baselineFunction,
        MutationVariant variant,
        bool scopeHasCheckedTypes,
        out BoundFunctionDecl patchedBound,
        out CoreFunction patchedCore)
    {
        patchedBound = null!;
        patchedCore = null!;

        if (variant.SubjectKind != MutationSubjectKind.Function
            || variant.Edit is not { Part: MutationEditedPart.Body, Intended: [(BoundExpr target, BoundExpr intended)] }
            || baselineFunction.Declared.Body is not { } baseBody
            || baselineFunction.Core.Body is not { } baseCoreBody)
        {
            return false;
        }

        if (scopeHasCheckedTypes && FunctionUsesCheckedTypes(baselineFunction.Declared, baselineHir.Analysis))
            return false;

        var patchKind = Classify(baselineFunction.Declared, target, intended, variant.Op,
            out var typedHirReplacement, out var newNameOrOp, out var newCoreOp, out var oldCoreOp);
        if (patchKind == PatchKind.None || typedHirReplacement is null)
            return false;

        var coreMatches = 0;
        var targetLoc = target.Location;
        var targetEnd = target.End;
        var newCoreBlock = RewriteCoreBlock(baseCoreBody.Block, patchKind, targetLoc, targetEnd,
            target, newNameOrOp, oldCoreOp, newCoreOp, ref coreMatches);
        if (coreMatches != 1 || ReferenceEquals(newCoreBlock, baseCoreBody.Block))
            return false;

        var hirMatches = 0;
        var newHirBody = RewriteHirBlock(baseBody, target, typedHirReplacement, ref hirMatches);
        if (hirMatches != 1 || ReferenceEquals(newHirBody, baseBody))
            return false;

        patchedBound = baselineFunction.Declared with { Body = newHirBody };
        patchedCore = baselineFunction.Core with { Body = baseCoreBody with { Block = newCoreBlock } };
        return true;
    }

    private static PatchKind Classify(
        BoundFunctionDecl enclosing,
        BoundExpr target,
        BoundExpr intended,
        MutationOp op,
        out BoundExpr? hirReplacement,
        out string? newText,
        out CoreBinaryOperator newCoreOp,
        out CoreBinaryOperator oldCoreOp)
    {
        hirReplacement = null;
        newText = null;
        newCoreOp = default;
        oldCoreOp = default;

        switch (op)
        {
            case MutationOp.MatchArmResultStep:
            case MutationOp.VariantValueStep:
            {
                if (target is BoundLiteral { Kind: LiteralKind.Boolean } tb
                    && intended is BoundLiteral { Kind: LiteralKind.Boolean } ib
                    && !string.Equals(tb.Value, ib.Value, StringComparison.Ordinal))
                {
                    if (FunctionHasDivOrValueMember(enclosing))
                        return PatchKind.None;
                    hirReplacement = tb with { Value = ib.Value };
                    newText = ib.Value;
                    return PatchKind.BooleanFlip;
                }
                if (target.Type is not null
                    && TryExtractVariantRename(target, intended, out var renamedName, out var typedRenamed))
                {
                    hirReplacement = typedRenamed;
                    newText = renamedName;
                    return PatchKind.VariantRename;
                }
                return PatchKind.None;
            }
            case MutationOp.RelationalSwap:
            {
                if (target is BoundBinary tb && intended is BoundBinary ib
                    && TryMapRelational(tb.Operator, out oldCoreOp)
                    && TryMapRelational(ib.Operator, out newCoreOp)
                    && oldCoreOp != newCoreOp
                    && !IsOptionType(tb.Left.Type) && !IsOptionType(tb.Right.Type)
                    && !FunctionHasDivOrValueMember(enclosing))
                {
                    hirReplacement = tb with { Operator = ib.Operator };
                    newText = ib.Operator;
                    return PatchKind.BinaryOperator;
                }
                return PatchKind.None;
            }
            case MutationOp.BooleanConnectiveSwap:
            {
                if (target is BoundBinary tb && intended is BoundBinary ib
                    && TryMapLogical(tb.Operator, out oldCoreOp)
                    && TryMapLogical(ib.Operator, out newCoreOp)
                    && oldCoreOp != newCoreOp
                    && !FunctionHasDivOrValueMember(enclosing))
                {
                    hirReplacement = tb with { Operator = ib.Operator };
                    newText = ib.Operator;
                    return PatchKind.BinaryOperator;
                }
                return PatchKind.None;
            }
            case MutationOp.ArithmeticSwap:
            {
                if (target is BoundBinary { Operator: "+" or "-" } tb
                    && intended is BoundBinary { Operator: "+" or "-" } ib
                    && tb.Operator != ib.Operator
                    && HirBinder.Unwrap(tb.Left) is not BoundLiteral
                    && HirBinder.Unwrap(tb.Right) is not BoundLiteral)
                {
                    oldCoreOp = tb.Operator == "+" ? CoreBinaryOperator.Add : CoreBinaryOperator.Subtract;
                    newCoreOp = ib.Operator == "+" ? CoreBinaryOperator.Add : CoreBinaryOperator.Subtract;
                    hirReplacement = tb with { Operator = ib.Operator };
                    newText = ib.Operator;
                    return PatchKind.BinaryOperator;
                }
                return PatchKind.None;
            }
            case MutationOp.NegationRemoval:
            {
                if (target is BoundUnary { Operator: "!" } tu
                    && !FunctionHasDivOrValueMember(enclosing))
                {
                    hirReplacement = tu.Operand;
                    return PatchKind.NegationRemoval;
                }
                return PatchKind.None;
            }
            default:
                return PatchKind.None;
        }
    }

    private static bool TryExtractVariantRename(
        BoundExpr target, BoundExpr intended, out string newName, out BoundExpr? typedReplacement)
    {
        newName = string.Empty;
        typedReplacement = null;
        switch (target)
        {
            case BoundPath { Parts.Length: >= 2 } path
                when intended is BoundPath { Parts.Length: >= 2 } ipath
                && path.Parts.Length == ipath.Parts.Length
                && path.Symbol is BoundVariantSymbol or BoundMemberSymbol:
            {
                newName = ipath.Parts[ipath.Parts.Length - 1];
                if (string.Equals(path.Parts[path.Parts.Length - 1], newName, StringComparison.Ordinal))
                    return false;
                var newParts = path.Parts.SetItem(path.Parts.Length - 1, newName);
                typedReplacement = path with { Parts = newParts, Symbol = RenameSymbol(path.Symbol, newName) };
                return true;
            }
            case BoundVariantReference vref when intended is BoundReference iref:
            {
                newName = iref.Name;
                if (string.Equals(vref.Name, newName, StringComparison.Ordinal))
                    return false;
                typedReplacement = vref with { Name = newName, Symbol = RenameSymbol(vref.Symbol, newName) };
                return true;
            }
            case BoundEnumMemberReference eref when intended is BoundReference iref:
            {
                newName = iref.Name;
                if (string.Equals(eref.Name, newName, StringComparison.Ordinal))
                    return false;
                typedReplacement = eref with { Name = newName, Symbol = RenameSymbol(eref.Symbol, newName) };
                return true;
            }
            default:
                return false;
        }
    }

    private static BoundSymbol? RenameSymbol(BoundSymbol? symbol, string newName) => symbol switch
    {
        BoundVariantSymbol v => v with { Name = newName },
        BoundMemberSymbol m => m with { Name = newName },
        _ => symbol,
    };

    private static bool TryMapRelational(string op, out CoreBinaryOperator coreOp)
    {
        switch (op)
        {
            case "<": coreOp = CoreBinaryOperator.Less; return true;
            case "<=": coreOp = CoreBinaryOperator.LessOrEqual; return true;
            case ">": coreOp = CoreBinaryOperator.Greater; return true;
            case ">=": coreOp = CoreBinaryOperator.GreaterOrEqual; return true;
            case "==": coreOp = CoreBinaryOperator.Equal; return true;
            case "!=": coreOp = CoreBinaryOperator.NotEqual; return true;
            default: coreOp = default; return false;
        }
    }

    private static bool TryMapLogical(string op, out CoreBinaryOperator coreOp)
    {
        switch (op)
        {
            case "&&": coreOp = CoreBinaryOperator.And; return true;
            case "||": coreOp = CoreBinaryOperator.Or; return true;
            default: coreOp = default; return false;
        }
    }

    private static bool IsOptionType(BoundType? type) =>
        type?.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" };

    private static bool FunctionHasDivOrValueMember(BoundFunctionDecl function)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(function))
        {
            switch (node)
            {
                case BoundBinary { Operator: "/" or "%" }:
                case BoundMemberAccess { Member: "Value" }:
                case BoundFieldReference { Name: "Value" }:
                    return true;
                case BoundPath path:
                    for (var i = 0; i < path.Parts.Length; i++)
                        if (string.Equals(path.Parts[i], "Value", StringComparison.Ordinal))
                            return true;
                    break;
            }
        }
        return false;
    }

    internal static bool FunctionUsesCheckedTypes(BoundFunctionDecl function, ModuleAnalysis analysis)
    {
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (function.ReturnType.Type is { } ret
            && Lowering.CheckCarriers.Carries(ret, analysis, typeParametersCarry: false, seen))
            return true;
        foreach (var p in function.Parameters)
            if (p.Type.Type is { } pt && Lowering.CheckCarriers.Carries(pt, analysis, typeParametersCarry: false, seen))
                return true;
        foreach (var node in HirWalk.DescendantsAndSelf(function))
        {
            if (node is BoundLanding or BoundConversion)
                return true;
            if (node is BoundExpr { Type: { } t }
                && t.Identity is BoundTypeIdentity.Declared
                && Lowering.CheckCarriers.Carries(t, analysis, typeParametersCarry: false, seen))
                return true;
        }
        return false;
    }

    // ── CoreIR single-node rewriter ─────────────────────────────────────────────────────────────────────────────

    private static bool SameOrigin(CoreOrigin origin, SourceLocation loc, SourceLocation? end) =>
        Equals(origin.Location, loc) && (end is null || origin.End is null || Equals(origin.End, end));

    private static CoreBlock RewriteCoreBlock(
        CoreBlock block, PatchKind kind, SourceLocation loc, SourceLocation? end,
        BoundExpr target, string? newText, CoreBinaryOperator oldOp, CoreBinaryOperator newOp, ref int matches)
    {
        var stmts = block.Statements;
        ImmutableArray<CoreStmt>.Builder? newStmts = null;
        for (var i = 0; i < stmts.Length; i++)
        {
            var s = stmts[i];
            var r = RewriteCoreStmt(s, kind, loc, end, target, newText, oldOp, newOp, ref matches);
            if (!ReferenceEquals(r, s))
            {
                if (newStmts is null)
                {
                    newStmts = ImmutableArray.CreateBuilder<CoreStmt>(stmts.Length);
                    for (var j = 0; j < i; j++) newStmts.Add(stmts[j]);
                }
                newStmts.Add(r);
            }
            else if (newStmts is not null)
            {
                newStmts.Add(s);
            }
        }
        var newResult = block.Result is null
            ? null
            : RewriteCoreExpr(block.Result, kind, loc, end, target, newText, oldOp, newOp, ref matches);
        if (newStmts is null && ReferenceEquals(newResult, block.Result))
            return block;
        return block with
        {
            Statements = newStmts is null ? stmts : newStmts.MoveToImmutable(),
            Result = newResult,
        };
    }

    private static CoreStmt RewriteCoreStmt(
        CoreStmt stmt, PatchKind kind, SourceLocation loc, SourceLocation? end,
        BoundExpr target, string? newText, CoreBinaryOperator oldOp, CoreBinaryOperator newOp, ref int matches)
    {
        switch (stmt)
        {
            case CoreLet let:
            {
                var v = RewriteCoreExpr(let.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, let.Value) ? let : let with { Value = v };
            }
            case CoreReturn ret:
            {
                var v = RewriteCoreExpr(ret.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, ret.Value) ? ret : ret with { Value = v };
            }
            case CoreReject rej:
            {
                var v = RewriteCoreExpr(rej.Error, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, rej.Error) ? rej : rej with { Error = v };
            }
            case CoreEmit em:
            {
                var v = RewriteCoreExpr(em.Event, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, em.Event) ? em : em with { Event = v };
            }
            case CoreIf cif:
            {
                var c = RewriteCoreExpr(cif.Condition, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var t = RewriteCoreBlock(cif.Then, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var e = cif.Else is null ? null : RewriteCoreBlock(cif.Else, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(c, cif.Condition) && ReferenceEquals(t, cif.Then) && ReferenceEquals(e, cif.Else)
                    ? cif
                    : cif with { Condition = c, Then = t, Else = e };
            }
            case CoreExprStatement es:
            {
                var v = RewriteCoreExpr(es.Expression, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, es.Expression) ? es : es with { Expression = v };
            }
            default:
                return stmt;
        }
    }

    private static CoreExpr RewriteCoreExpr(
        CoreExpr expr, PatchKind kind, SourceLocation loc, SourceLocation? end,
        BoundExpr target, string? newText, CoreBinaryOperator oldOp, CoreBinaryOperator newOp, ref int matches)
    {
        if (SameOrigin(expr.Origin, loc, end))
        {
            switch (kind)
            {
                case PatchKind.BooleanFlip when expr is CoreLiteral { Kind: LiteralKind.Boolean } lit:
                    matches++;
                    return lit with { Value = newText! };
                case PatchKind.VariantRename when expr is CoreSymbolRef { Kind: CoreSymbolKind.Variant or CoreSymbolKind.EnumMember } sym:
                    matches++;
                    return sym with { Name = newText!, Symbol = RenameSymbol(sym.Symbol, newText!)! };
                case PatchKind.VariantRename when expr is CoreCaseConstruct { Payload.IsEmpty: true } cc:
                    matches++;
                    return cc with { Case = newText! };
                case PatchKind.BinaryOperator when expr is CoreBinary bin && bin.Operator == oldOp:
                    matches++;
                    return bin with { Operator = newOp };
                case PatchKind.NegationRemoval when expr is CoreUnary { Operator: CoreUnaryOperator.Not } un:
                    matches++;
                    return un.Operand;
            }
        }

        switch (expr)
        {
            case CoreBinary bin:
            {
                var l = RewriteCoreExpr(bin.Left, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var r = RewriteCoreExpr(bin.Right, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(l, bin.Left) && ReferenceEquals(r, bin.Right) ? bin : bin with { Left = l, Right = r };
            }
            case CoreUnary un:
            {
                var o = RewriteCoreExpr(un.Operand, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(o, un.Operand) ? un : un with { Operand = o };
            }
            case CoreConditional cond:
            {
                var c = RewriteCoreExpr(cond.Condition, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var t = RewriteCoreExpr(cond.Then, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var e = RewriteCoreExpr(cond.Else, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(c, cond.Condition) && ReferenceEquals(t, cond.Then) && ReferenceEquals(e, cond.Else)
                    ? cond
                    : cond with { Condition = c, Then = t, Else = e };
            }
            case CoreBlock blk:
                return RewriteCoreBlock(blk, kind, loc, end, target, newText, oldOp, newOp, ref matches);
            case CoreDecision dec:
            {
                var scs = dec.Scrutinees;
                ImmutableArray<CoreScrutinee>.Builder? newScs = null;
                for (var i = 0; i < scs.Length; i++)
                {
                    var s = scs[i];
                    var v = RewriteCoreExpr(s.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                    if (!ReferenceEquals(v, s.Value))
                    {
                        if (newScs is null)
                        {
                            newScs = ImmutableArray.CreateBuilder<CoreScrutinee>(scs.Length);
                            for (var j = 0; j < i; j++) newScs.Add(scs[j]);
                        }
                        newScs.Add(s with { Value = v });
                    }
                    else if (newScs is not null) newScs.Add(s);
                }
                var branches = dec.Branches;
                ImmutableArray<CoreBranch>.Builder? newBranches = null;
                for (var i = 0; i < branches.Length; i++)
                {
                    var br = branches[i];
                    var g = br.Guard is null ? null : RewriteCoreExpr(br.Guard, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                    var b = RewriteCoreExpr(br.Body, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                    if (!ReferenceEquals(g, br.Guard) || !ReferenceEquals(b, br.Body))
                    {
                        if (newBranches is null)
                        {
                            newBranches = ImmutableArray.CreateBuilder<CoreBranch>(branches.Length);
                            for (var j = 0; j < i; j++) newBranches.Add(branches[j]);
                        }
                        newBranches.Add(br with { Guard = g, Body = b });
                    }
                    else if (newBranches is not null) newBranches.Add(br);
                }
                if (newScs is null && newBranches is null) return dec;
                return dec with
                {
                    Scrutinees = newScs is null ? scs : newScs.MoveToImmutable(),
                    Branches = newBranches is null ? branches : newBranches.MoveToImmutable(),
                };
            }
            case CoreCall call:
            {
                var args = RewriteCoreExprArray(call.Arguments, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return args.Equals(call.Arguments) ? call : call with { Arguments = args };
            }
            case CoreIntrinsicCall ic:
            {
                var args = RewriteCoreExprArray(ic.Arguments, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return args.Equals(ic.Arguments) ? ic : ic with { Arguments = args };
            }
            case CoreMember m:
            {
                var o = RewriteCoreExpr(m.Object, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(o, m.Object) ? m : m with { Object = o };
            }
            case CoreIndex ix:
            {
                var c = RewriteCoreExpr(ix.Collection, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var i = RewriteCoreExpr(ix.Index, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(c, ix.Collection) && ReferenceEquals(i, ix.Index) ? ix : ix with { Collection = c, Index = i };
            }
            case CoreConversion conv:
            {
                var o = RewriteCoreExpr(conv.Operand, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(o, conv.Operand) ? conv : conv with { Operand = o };
            }
            case CoreSome some:
            {
                var v = RewriteCoreExpr(some.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, some.Value) ? some : some with { Value = v };
            }
            case CoreListLiteral list:
            {
                var els = RewriteCoreExprArray(list.Elements, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return els.Equals(list.Elements) ? list : list with { Elements = els };
            }
            case CoreRecord rec:
            {
                var fields = RewriteCoreFieldValues(rec.Fields, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return fields.Equals(rec.Fields) ? rec : rec with { Fields = fields };
            }
            case CoreCaseConstruct cc when !cc.Payload.IsEmpty:
            {
                var fields = RewriteCoreFieldValues(cc.Payload, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return fields.Equals(cc.Payload) ? cc : cc with { Payload = fields };
            }
            case CoreRecordUpdate ru:
            {
                var b = RewriteCoreExpr(ru.Receiver, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                var fields = RewriteCoreFieldValues(ru.Updates, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(b, ru.Receiver) && fields.Equals(ru.Updates) ? ru : ru with { Receiver = b, Updates = fields };
            }
            case CoreRounding rnd:
            {
                var v = RewriteCoreExpr(rnd.Operand, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, rnd.Operand) ? rnd : rnd with { Operand = v };
            }
            case CoreLambda lam:
            {
                var b = RewriteCoreExpr(lam.Body, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(b, lam.Body) ? lam : lam with { Body = b };
            }
            case CoreNarrowed nar:
            {
                var v = RewriteCoreExpr(nar.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
                return ReferenceEquals(v, nar.Value) ? nar : nar with { Value = v };
            }
            default:
                return expr;
        }
    }

    private static ImmutableArray<CoreExpr> RewriteCoreExprArray(
        ImmutableArray<CoreExpr> items, PatchKind kind, SourceLocation loc, SourceLocation? end,
        BoundExpr target, string? newText, CoreBinaryOperator oldOp, CoreBinaryOperator newOp, ref int matches)
    {
        ImmutableArray<CoreExpr>.Builder? builder = null;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var rewritten = RewriteCoreExpr(item, kind, loc, end, target, newText, oldOp, newOp, ref matches);
            if (!ReferenceEquals(rewritten, item))
            {
                if (builder is null)
                {
                    builder = ImmutableArray.CreateBuilder<CoreExpr>(items.Length);
                    for (var j = 0; j < i; j++) builder.Add(items[j]);
                }
                builder.Add(rewritten);
            }
            else if (builder is not null) builder.Add(item);
        }
        return builder is null ? items : builder.MoveToImmutable();
    }

    private static ImmutableArray<CoreFieldValue> RewriteCoreFieldValues(
        ImmutableArray<CoreFieldValue> items, PatchKind kind, SourceLocation loc, SourceLocation? end,
        BoundExpr target, string? newText, CoreBinaryOperator oldOp, CoreBinaryOperator newOp, ref int matches)
    {
        ImmutableArray<CoreFieldValue>.Builder? builder = null;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var rewritten = RewriteCoreExpr(item.Value, kind, loc, end, target, newText, oldOp, newOp, ref matches);
            if (!ReferenceEquals(rewritten, item.Value))
            {
                if (builder is null)
                {
                    builder = ImmutableArray.CreateBuilder<CoreFieldValue>(items.Length);
                    for (var j = 0; j < i; j++) builder.Add(items[j]);
                }
                builder.Add(item with { Value = rewritten });
            }
            else if (builder is not null) builder.Add(item);
        }
        return builder is null ? items : builder.MoveToImmutable();
    }

    // ── HIR single-node rewriter ────────────────────────────────────────────────────────────────────────────────

    private static BoundBlock RewriteHirBlock(BoundBlock block, BoundExpr target, BoundExpr replacement, ref int matches)
    {
        var stmts = block.Statements;
        ImmutableArray<BoundStmt>.Builder? newStmts = null;
        for (var i = 0; i < stmts.Length; i++)
        {
            var s = stmts[i];
            var r = RewriteHirStmt(s, target, replacement, ref matches);
            if (!ReferenceEquals(r, s))
            {
                if (newStmts is null)
                {
                    newStmts = ImmutableArray.CreateBuilder<BoundStmt>(stmts.Length);
                    for (var j = 0; j < i; j++) newStmts.Add(stmts[j]);
                }
                newStmts.Add(r);
            }
            else if (newStmts is not null) newStmts.Add(s);
        }
        var newResult = block.Result is null ? null : RewriteHirExpr(block.Result, target, replacement, ref matches);
        if (newStmts is null && ReferenceEquals(newResult, block.Result))
            return block;
        return block with
        {
            Statements = newStmts is null ? stmts : newStmts.MoveToImmutable(),
            Result = newResult,
        };
    }

    private static BoundStmt RewriteHirStmt(BoundStmt stmt, BoundExpr target, BoundExpr replacement, ref int matches)
    {
        switch (stmt)
        {
            case BoundLet let:
            {
                var v = RewriteHirExpr(let.Value, target, replacement, ref matches);
                return ReferenceEquals(v, let.Value) ? let : let with { Value = v };
            }
            case BoundReturn ret:
            {
                var v = RewriteHirExpr(ret.Value, target, replacement, ref matches);
                return ReferenceEquals(v, ret.Value) ? ret : ret with { Value = v };
            }
            case BoundReject rej:
            {
                var v = RewriteHirExpr(rej.Error, target, replacement, ref matches);
                return ReferenceEquals(v, rej.Error) ? rej : rej with { Error = v };
            }
            case BoundEmit em:
            {
                var v = RewriteHirExpr(em.Event, target, replacement, ref matches);
                return ReferenceEquals(v, em.Event) ? em : em with { Event = v };
            }
            case BoundIf bif:
            {
                var c = RewriteHirExpr(bif.Condition, target, replacement, ref matches);
                var t = RewriteHirBlock(bif.Then, target, replacement, ref matches);
                var e = bif.Else is null ? null : RewriteHirBlock(bif.Else, target, replacement, ref matches);
                return ReferenceEquals(c, bif.Condition) && ReferenceEquals(t, bif.Then) && ReferenceEquals(e, bif.Else)
                    ? bif
                    : bif with { Condition = c, Then = t, Else = e };
            }
            case BoundExpressionStatement es:
            {
                var v = RewriteHirExpr(es.Expression, target, replacement, ref matches);
                return ReferenceEquals(v, es.Expression) ? es : es with { Expression = v };
            }
            default:
                return stmt;
        }
    }

    private static BoundExpr RewriteHirExpr(BoundExpr expr, BoundExpr target, BoundExpr replacement, ref int matches)
    {
        if (ReferenceEquals(expr, target))
        {
            matches++;
            return replacement;
        }
        switch (expr)
        {
            case BoundBinary bin:
            {
                var l = RewriteHirExpr(bin.Left, target, replacement, ref matches);
                var r = RewriteHirExpr(bin.Right, target, replacement, ref matches);
                return ReferenceEquals(l, bin.Left) && ReferenceEquals(r, bin.Right) ? bin : bin with { Left = l, Right = r };
            }
            case BoundUnary un:
            {
                var o = RewriteHirExpr(un.Operand, target, replacement, ref matches);
                return ReferenceEquals(o, un.Operand) ? un : un with { Operand = o };
            }
            case BoundConditional cond:
            {
                var c = RewriteHirExpr(cond.Condition, target, replacement, ref matches);
                var t = RewriteHirExpr(cond.Then, target, replacement, ref matches);
                var e = RewriteHirExpr(cond.Else, target, replacement, ref matches);
                return ReferenceEquals(c, cond.Condition) && ReferenceEquals(t, cond.Then) && ReferenceEquals(e, cond.Else)
                    ? cond
                    : cond with { Condition = c, Then = t, Else = e };
            }
            case BoundBlock blk:
                return RewriteHirBlock(blk, target, replacement, ref matches);
            case BoundMatch m:
            {
                var subj = RewriteHirExpr(m.Subject, target, replacement, ref matches);
                var arms = m.Arms;
                ImmutableArray<BoundMatchArm>.Builder? newArms = null;
                for (var i = 0; i < arms.Length; i++)
                {
                    var arm = arms[i];
                    var g = arm.Guard is null ? null : RewriteHirExpr(arm.Guard, target, replacement, ref matches);
                    var b = RewriteHirExpr(arm.Body, target, replacement, ref matches);
                    if (!ReferenceEquals(g, arm.Guard) || !ReferenceEquals(b, arm.Body))
                    {
                        if (newArms is null)
                        {
                            newArms = ImmutableArray.CreateBuilder<BoundMatchArm>(arms.Length);
                            for (var j = 0; j < i; j++) newArms.Add(arms[j]);
                        }
                        newArms.Add(arm with { Guard = g, Body = b });
                    }
                    else if (newArms is not null) newArms.Add(arm);
                }
                if (ReferenceEquals(subj, m.Subject) && newArms is null) return m;
                return m with { Subject = subj, Arms = newArms is null ? arms : newArms.MoveToImmutable() };
            }
            case BoundCall call:
            {
                var callee = RewriteHirExpr(call.Callee, target, replacement, ref matches);
                var recv = call.Receiver is null ? null : RewriteHirExpr(call.Receiver, target, replacement, ref matches);
                var args = RewriteHirExprArray(call.Arguments, target, replacement, ref matches);
                return ReferenceEquals(callee, call.Callee) && ReferenceEquals(recv, call.Receiver) && args.Equals(call.Arguments)
                    ? call
                    : call with { Callee = callee, Receiver = recv, Arguments = args };
            }
            case BoundMemberAccess ma:
            {
                var o = RewriteHirExpr(ma.Object, target, replacement, ref matches);
                return ReferenceEquals(o, ma.Object) ? ma : ma with { Object = o };
            }
            case BoundIndex ix:
            {
                var c = RewriteHirExpr(ix.Collection, target, replacement, ref matches);
                var i = RewriteHirExpr(ix.Index, target, replacement, ref matches);
                return ReferenceEquals(c, ix.Collection) && ReferenceEquals(i, ix.Index) ? ix : ix with { Collection = c, Index = i };
            }
            case BoundConversion conv:
            {
                var o = RewriteHirExpr(conv.Operand, target, replacement, ref matches);
                return ReferenceEquals(o, conv.Operand) ? conv : conv with { Operand = o };
            }
            case BoundSome some:
            {
                var v = RewriteHirExpr(some.Value, target, replacement, ref matches);
                return ReferenceEquals(v, some.Value) ? some : some with { Value = v };
            }
            case BoundList list:
            {
                var els = RewriteHirExprArray(list.Elements, target, replacement, ref matches);
                return els.Equals(list.Elements) ? list : list with { Elements = els };
            }
            case BoundRecord rec:
            {
                var fields = RewriteHirFieldInits(rec.Fields, target, replacement, ref matches);
                return fields.Equals(rec.Fields) ? rec : rec with { Fields = fields };
            }
            case BoundWith w:
            {
                var b = RewriteHirExpr(w.Base, target, replacement, ref matches);
                var u = RewriteHirExprArray(w.Updates, target, replacement, ref matches);
                return ReferenceEquals(b, w.Base) && u.Equals(w.Updates) ? w : w with { Base = b, Updates = u };
            }
            case BoundFieldInit fi:
            {
                var v = RewriteHirExpr(fi.Value, target, replacement, ref matches);
                return ReferenceEquals(v, fi.Value) ? fi : fi with { Value = v };
            }
            case BoundRounded rnd:
            {
                var v = RewriteHirExpr(rnd.Operand, target, replacement, ref matches);
                return ReferenceEquals(v, rnd.Operand) ? rnd : rnd with { Operand = v };
            }
            case BoundLambda lam:
            {
                var b = RewriteHirExpr(lam.Body, target, replacement, ref matches);
                return ReferenceEquals(b, lam.Body) ? lam : lam with { Body = b };
            }
            case BoundPresentRead pr:
            {
                var o = RewriteHirExpr(pr.Operand, target, replacement, ref matches);
                return ReferenceEquals(o, pr.Operand) ? pr : pr with { Operand = o };
            }
            default:
                return expr;
        }
    }

    private static ImmutableArray<BoundExpr> RewriteHirExprArray(
        ImmutableArray<BoundExpr> items, BoundExpr target, BoundExpr replacement, ref int matches)
    {
        ImmutableArray<BoundExpr>.Builder? builder = null;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var r = RewriteHirExpr(item, target, replacement, ref matches);
            if (!ReferenceEquals(r, item))
            {
                if (builder is null)
                {
                    builder = ImmutableArray.CreateBuilder<BoundExpr>(items.Length);
                    for (var j = 0; j < i; j++) builder.Add(items[j]);
                }
                builder.Add(r);
            }
            else if (builder is not null) builder.Add(item);
        }
        return builder is null ? items : builder.MoveToImmutable();
    }

    private static ImmutableArray<BoundFieldInit> RewriteHirFieldInits(
        ImmutableArray<BoundFieldInit> items, BoundExpr target, BoundExpr replacement, ref int matches)
    {
        ImmutableArray<BoundFieldInit>.Builder? builder = null;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var v = RewriteHirExpr(item.Value, target, replacement, ref matches);
            if (!ReferenceEquals(v, item.Value))
            {
                if (builder is null)
                {
                    builder = ImmutableArray.CreateBuilder<BoundFieldInit>(items.Length);
                    for (var j = 0; j < i; j++) builder.Add(items[j]);
                }
                builder.Add(item with { Value = v });
            }
            else if (builder is not null) builder.Add(item);
        }
        return builder is null ? items : builder.MoveToImmutable();
    }
}
