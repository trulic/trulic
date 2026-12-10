using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the statements of a body on the writer of its <see cref="CoreEmitContext"/>. The body's core IR
/// decides each statement's form, the C# name of each <c>let</c>, the blocks that an <c>if</c> and the arms of a
/// statement <c>match</c> run, and the arms that a <c>match</c> or a <c>table</c> a <c>let</c> holds or the body returns
/// takes. Values are written from the syntax that each core node lowers.</summary>
internal sealed partial class ExpressionEmitSession
{
    /// <summary>What the returns of one body build: the success and error types of its result, the functions whose
    /// rejections propagate through it, and the temporaries it has numbered.</summary>
    internal sealed class StatementFrame(
        string? returnType, string? errorType, IReadOnlyDictionary<string, string>? rejectingFunctions, int firstTemp = 0)
    {
        public string? ReturnType { get; } = returnType;

        public string? ErrorType { get; } = errorType;

        public IReadOnlyDictionary<string, string>? RejectingFunctions { get; } = rejectingFunctions;

        /// <summary>The number the next temporary of the body takes.</summary>
        public int Temps { get; set; } = firstTemp;
    }

    /// <summary>Writes <paramref name="block"/>, which <paramref name="core"/> lowers.</summary>
    internal void WriteBlock(CoreEmitContext body, CoreBlock core, Block block, StatementFrame frame)
    {
        if (core.Statements.Length != block.Statements.Count || (core.Result is null) != (block.TrailingExpr is null))
            throw Unpaired(block, core);
        for (var i = 0; i < block.Statements.Count; i++)
            WriteStatement(body, core.Statements[i], block.Statements[i], frame);
        if (block.TrailingExpr is { } trailing)
            WriteResult(body, core.Result!, trailing, frame);
    }

    /// <summary>Writes the rejection of a failed <c>check</c>: the <c>reject</c> of <paramref name="rejects"/>.</summary>
    internal void WriteCheckRejection(IndentedCodeWriter writer, AstNode rejects, StatementFrame frame)
    {
        var hoisted = WriteHoistPrelude(writer, rejects, frame, exempt: null);
        try
        {
            WriteReject(writer, rejects, frame);
        }
        finally
        {
            ReleaseHoisted(hoisted);
        }
    }

    private static InvalidOperationException Unpaired(AstNode written, CoreNode core) =>
        new($"the {written.GetType().Name} at {written.Location} lowers to {core.GetType().Name}");

    /// <summary>The value a block ends with: a statement <c>match</c>, or the body's return.</summary>
    private void WriteResult(CoreEmitContext body, CoreExpr core, AstNode trailing, StatementFrame frame)
    {
        var writer = body.Writer;
        writer.WriteRendered(StatementLineStore(trailing.Location, writer.CurrentIndent));
        writer.WriteRendered(LineDirective(trailing.Location, writer.CurrentIndent));
        var propagated = StatementRulePropagates(trailing, frame.ErrorType, frame.RejectingFunctions);
        var hoisted = WriteHoistPrelude(writer, trailing, frame, exempt: propagated ? trailing : null);
        try
        {
            if (trailing is MatchExpr statementMatch && BlockReturnSemantics.IsStatementShaped(statementMatch))
                WriteMatchStatement(body, DecisionOf(core, trailing), statementMatch, frame);
            else if (trailing is MatchExpr valueMatch && !propagated)
                WriteDecisionReturn(writer, DecisionOf(core, valueMatch), valueMatch, frame);
            else if (propagated)
                writer.WriteRenderedLine($"return {ReturnOperand(Emit(trailing))};");
            else
                writer.WriteRenderedLine($"return {ReturnOperand(EmitResultOk(trailing, frame.ReturnType, frame.ErrorType))};");
        }
        finally
        {
            ReleaseHoisted(hoisted);
        }
    }

    private void WriteStatement(CoreEmitContext body, CoreStmt core, AstNode node, StatementFrame frame)
    {
        var writer = body.Writer;
        writer.WriteRendered(StatementLineStore(node.Location, writer.CurrentIndent));
        writer.WriteRendered(LineDirective(node.Location, writer.CurrentIndent));
        var (hoistRoot, exempt) = node switch
        {
            LetStatement let => (let.Value, Propagates(let.Value, frame) ? let.Value : null),
            ReturnStatement ret => (ret.Value, Propagates(ret.Value, frame) ? ret.Value : null),
            RejectStatement rej => (rej.Error, null),
            EmitStatement emit => (emit.Event, null),
            IfStatement ifs => (ifs.Condition, null),
            ExprStatement { Expression: MatchExpr match } => (match, null),
            ExprStatement expr => (expr.Expression, Propagates(expr.Expression, frame) ? expr.Expression : null),
            _ => (node, (AstNode?)null),
        };
        var hoisted = WriteHoistPrelude(writer, hoistRoot, frame, exempt);
        try
        {
            WriteStatementCore(body, core, node, frame);
        }
        finally
        {
            ReleaseHoisted(hoisted);
        }
    }

    private bool Propagates(AstNode value, StatementFrame frame) =>
        StatementRulePropagates(value, frame.ErrorType, frame.RejectingFunctions);

    private void WriteStatementCore(CoreEmitContext body, CoreStmt core, AstNode node, StatementFrame frame)
    {
        var writer = body.Writer;
        switch (core, node)
        {
            case (CoreLet let, LetStatement written):
                WriteLet(body, let, written, frame);
                break;
            case (CoreReturn ret, ReturnStatement written):
                WriteReturn(writer, ret.Value, written.Value, frame);
                break;
            case (CoreReject, RejectStatement written):
                WriteReject(writer, written.Error, frame);
                break;
            case (CoreEmit, EmitStatement written):
                writer.WriteRenderedLine($"__intents.Add({EmitResolvedReceiver(written.Event)});");
                break;
            case (CoreIf @if, IfStatement written):
                WriteIf(body, @if, written, frame);
                break;
            case (CoreExprStatement statement, ExprStatement { Expression: MatchExpr match }):
                WriteMatchStatement(body, DecisionOf(statement.Expression, match), match, frame);
                break;
            case (CoreExprStatement statement, MatchExpr match):
                WriteMatchStatement(body, DecisionOf(statement.Expression, match), match, frame);
                break;
            case (CoreExprStatement, ExprStatement written):
                if (Propagates(written.Expression, frame))
                {
                    var temp = $"@__trulic_r{frame.Temps++}";
                    writer.WriteRenderedLine($"{EmittedTypeNames.Result}<{EmittedTypeOf(written.Expression)}, {frame.ErrorType}> {temp} = {Emit(written.Expression)};");
                    writer.WriteRenderedLine($"if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({temp}.Error)")};");
                }
                // A call the prelude hoisted has run there.
                else if (HoistedTextOf(written.Expression) is null)
                {
                    writer.WriteRenderedLine($"{Emit(written.Expression)};");
                }
                break;
            case (CoreExprStatement, not (LetStatement or ReturnStatement or RejectStatement or EmitStatement or IfStatement)):
                writer.WriteRenderedLine($"{Emit(node)};");
                break;
            default:
                throw Unpaired(node, core);
        }
    }

    private void WriteLet(CoreEmitContext body, CoreLet core, LetStatement let, StatementFrame frame)
    {
        var writer = body.Writer;
        var letName = body.NameOf(core.Local);
        string letType;
        if (Propagates(let.Value, frame))
        {
            var temp = $"@__trulic_r{frame.Temps++}";
            letType = EmittedTypeOf(let.Value);
            writer.WriteRenderedLine($"{EmittedTypeNames.Result}<{letType}, {frame.ErrorType}> {temp} = {Emit(let.Value)};");
            writer.WriteRenderedLine($"if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({temp}.Error)")};");
            var held = $"{temp}.Value";
            if (let.TypeAnnotation is not null
                && _typeAnalysis?.BindType(let.TypeAnnotation) is { } annotated
                && LandPropagated(held, let.Value, annotated) is { } landed)
            {
                letType = Common.ResolveType(let.TypeAnnotation);
                held = landed;
            }
            writer.WriteRenderedLine($"{letType} {letName} = {held};");
        }
        else
        {
            var constantLet = let.TypeAnnotation is null
                && Analysis.Binding.WholeNumberConstants.AllResultsFold(let.Value);
            letType = let.TypeAnnotation is not null
                ? Common.ResolveType(let.TypeAnnotation)
                : constantLet ? "long" : EmittedTypeOf(let.Value);
            var pin = let.TypeAnnotation is null ? _typeAnalysis?.Typed.PinOf(let) : null;
            Func<AstNode, string> BranchValue(Analysis.BoundType? join) => branch =>
            {
                var value = branch is ExprStatement { Expression: var expression } ? expression : branch;
                return let.TypeAnnotation is not null
                    ? EmitCoerced(value, let.TypeAnnotation)
                    : EmitBranchValue(value, join);
            };
            if (let.Value is MatchExpr letMatch)
            {
                var stagedName = $"@__trulic_m{frame.Temps++}";
                writer.WriteLine($"{letType} {stagedName} = default!;");
                var join = let.TypeAnnotation is null ? UntargetedJoinOf(letMatch) : null;
                WriteDecisionAssignment(writer, DecisionOf(core.Value, letMatch), letMatch, stagedName, BranchValue(join));
                writer.WriteLine($"{letType} {letName} = {stagedName};");
            }
            else if (let.Value is TableExpr letTable
                     && !CanEmitDirectBooleanTable(letTable, LiveRows(letTable)))
            {
                var stagedName = $"@__trulic_m{frame.Temps++}";
                writer.WriteLine($"{letType} {stagedName} = default!;");
                var join = let.TypeAnnotation is null ? UntargetedJoinOf(letTable) : null;
                WriteDecisionAssignment(writer, DecisionOf(core.Value, letTable), letTable, stagedName, BranchValue(join));
                writer.WriteLine($"{letType} {letName} = {stagedName};");
            }
            else
            {
                var held = pin is not null && HoldsStoredOfAnotherType(let.Value, pin)
                    ? EmitCoerced(let.Value, pin)
                    : EmitCoerced(let.Value, let.TypeAnnotation);
                writer.WriteRenderedLine($"{letType} {letName} = {held};");
            }
        }
        writer.WriteRendered(EmitBindingRecord(letName, letType, let.Name, pii: false, writer.CurrentIndent));
    }

    private void WriteReturn(IndentedCodeWriter writer, CoreExpr core, AstNode value, StatementFrame frame)
    {
        var propagates = Propagates(value, frame);
        if (value is MatchExpr returnMatch && !propagates && !CanEmitDirectBooleanSwitch(returnMatch, LiveArms(returnMatch)))
        {
            WriteDecisionReturn(writer, DecisionOf(core, returnMatch), returnMatch, frame);
        }
        else if (value is TableExpr returnTable && !propagates && !CanEmitDirectBooleanTable(returnTable, LiveRows(returnTable)))
        {
            WriteDecisionReturn(writer, DecisionOf(core, returnTable), returnTable, frame);
        }
        else if (propagates)
        {
            var returned = $"@__trulic_r{frame.Temps}";
            if (_successReturnType is not null
                && LandPropagated($"{returned}.Value", value, _typeAnalysis?.BindType(_successReturnType)) is { } landed)
            {
                frame.Temps++;
                writer.WriteRenderedLine($"{EmittedTypeNames.Result}<{EmittedTypeOf(value)}, {frame.ErrorType}> {returned} = {Emit(value)};");
                writer.WriteRenderedLine($"if ({returned}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({returned}.Error)")};");
                writer.WriteRenderedLine($"return {ReturnOperand($"{EmittedTypeNames.Result}.Ok<{frame.ReturnType}, {frame.ErrorType}>({landed})")};");
            }
            else
            {
                // The callee returns the body's own result type.
                writer.WriteRenderedLine($"return {ReturnOperand(Emit(value))};");
            }
        }
        else
        {
            writer.WriteRenderedLine($"return {ReturnOperand(EmitResultOk(value, frame.ReturnType, frame.ErrorType))};");
        }
    }

    private void WriteReject(IndentedCodeWriter writer, AstNode error, StatementFrame frame)
    {
        if (frame.ReturnType is not null && frame.ErrorType is not null)
            writer.WriteRenderedLine($"return {ReturnOperand(EmitResultError(error, frame.ReturnType, frame.ErrorType))};");
        else
            writer.WriteRenderedLine($"{Unexpected(OwnedValue(_typeAnalysis?.ClauseFreeReject(error).OwnedRejection) ?? Emit(error))};");
    }

    private void WriteIf(CoreEmitContext body, CoreIf core, IfStatement written, StatementFrame frame)
    {
        var writer = body.Writer;
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        if (_emitBranchTracking)
        {
            Branches.Record(new EmittedBranchSite(branchId, BranchSiteKind.If, written.Location,
            [
                new BranchOutcome(1, written.ThenBlock.Location, written.ThenBlock.End),
                new BranchOutcome(0, written.ElseBlock?.Location ?? written.Location, written.ElseBlock?.End),
            ]));
        }
        writer.WriteRenderedLine($"if ({EmitCondition(written.Condition)})");
        using (writer.Block())
        {
            writer.WriteRendered(RecordBranchCall(branchId, 1, writer.CurrentIndent));
            WriteBlock(body, core.Then, written.ThenBlock, frame);
        }
        if (core.Else is { } otherwise)
        {
            writer.WriteLine("else");
            using (writer.Block())
            {
                writer.WriteRendered(RecordBranchCall(branchId, 0, writer.CurrentIndent));
                WriteBlock(body, otherwise, written.ElseBlock ?? throw Unpaired(written, core), frame);
            }
        }
        else if (_emitBranchTracking)
        {
            writer.WriteLine("else");
            using (writer.Block())
                writer.WriteRendered(RecordBranchCall(branchId, 0, writer.CurrentIndent));
        }
    }

    /// <summary>Writes a <c>match</c> whose arms run statements: each live arm tests the subject in a block of its own,
    /// and runs the body of the branch <paramref name="decision"/> lowers it to.</summary>
    private void WriteMatchStatement(CoreEmitContext body, CoreDecision decision, MatchExpr match, StatementFrame frame)
    {
        var writer = body.Writer;
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subject = EmitMatchSubject(match);
        var subjectName = NextMatchTemp("subject");
        var matchedName = NextMatchTemp("matched");
        writer.WriteRenderedLine($"{MatchSubjectType(match)} {subjectName} = {subject};");
        if (HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, subjectName) is { } merge)
            writer.WriteRenderedLine(merge);
        writer.WriteLine($"bool {matchedName} = false;");
        foreach (var (arm, armIndex) in liveArms)
        {
            var branch = decision.Branches.FirstOrDefault(candidate => candidate.SourceIndex == armIndex)
                ?? throw Unpaired(arm, decision);
            var (pattern, when) = EmitArm(() => EmitArmPattern(match, arm.Pattern), arm.Guard);
            var test = IndependentArmTest(match, arm.Pattern, subjectName, pattern, when);
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if (!{matchedName} && ({test}))");
                using (writer.Block())
                {
                    writer.WriteLine($"{matchedName} = true;");
                    writer.WriteRendered(RecordBranchCall(matchBranchId, armIndex, writer.CurrentIndent));
                    WriteArmBody(body, branch.Body, arm.Body, frame);
                }
            }
        }
        if (AlwaysExits(match))
        {
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
            return;
        }
        writer.WriteLine($"if (!{matchedName})");
        using (writer.Indent())
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    /// <summary>Writes the body of a statement <c>match</c> arm. An arm written as one statement lowers to a block of
    /// that statement, and an arm written as a value to a block of that value.</summary>
    private void WriteArmBody(CoreEmitContext body, CoreExpr core, AstNode written, StatementFrame frame)
    {
        var lowered = Unwrapped(core);
        if (written is Block block)
        {
            WriteBlock(body, lowered as CoreBlock ?? throw Unpaired(written, core), block, frame);
            return;
        }
        var statement = lowered switch
        {
            CoreBlock { Statements: [var only], Result: null } => only,
            CoreBlock { Statements.Length: 0, Result: { } value } => new CoreExprStatement(value.Origin, value),
            _ => new CoreExprStatement(lowered.Origin, lowered),
        };
        WriteStatement(body, statement, written, frame);
    }

    /// <summary>The decision that <paramref name="core"/> lowers the <c>match</c> or <c>table</c>
    /// <paramref name="written"/> to.</summary>
    private static CoreDecision DecisionOf(CoreExpr core, AstNode written) =>
        Unwrapped(core) switch
        {
            CoreDecision { Kind: CoreDecisionKind.Match } decision when written is MatchExpr => decision,
            CoreDecision { Kind: CoreDecisionKind.Table } decision when written is TableExpr => decision,
            CoreBlock { Statements.Length: 0, Result: { } value } => DecisionOf(value, written),
            _ => throw Unpaired(written, core),
        };

    /// <summary><paramref name="core"/> without the conversion or the landing of the slot it fills.</summary>
    private static CoreExpr Unwrapped(CoreExpr core) => core switch
    {
        CoreConversion conversion => Unwrapped(conversion.Operand),
        CoreLanding landing => Unwrapped(landing.Operand),
        _ => core,
    };

    private bool AlwaysExits(AstNode body) => BodyFlow.FallOff(body, _typeAnalysis) is null;
}
