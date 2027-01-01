using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Mutation;
using ReplayKind = Trulic.Verification.ProofPolicy.ReplayKind;

namespace Trulic.Verification.Smt;

/// <summary>The values that a compared pair names, which the equivalence sample tries before its random draws: each
/// text literal, and each exact number that a literal states or a referenced constant holds.</summary>
internal sealed record EquivalenceSeeds(IReadOnlyList<string> Texts, IReadOnlyList<Trulic.Runtime.Rational> Numbers)
{
    /// <summary>The values in the rows of the explored rule, each with the values that it holds. Null when the search uses
    /// no value that a row or an example states.</summary>
    internal IReadOnlyList<object>? RowValues { get; init; }

    /// <summary>Each value of a <see cref="HostScalar"/> that a literal writes, with the values next to it.</summary>
    internal IReadOnlyList<object> HostValues { get; init; } = [];

    internal static readonly EquivalenceSeeds None = new([], []);
}

public sealed partial class ConjectureSampler
{
    private static string EquivalenceInputText(object? value) => value switch
    {
        string text => ShownText.Quoted(text),
        RecordValue record => record.TypeName + " { " + string.Join(", ", record.Fields.Select(field => field.Key + ": " + EquivalenceInputText(field.Value))) + " }",
        _ => Show(value),
    };

    private static object[] StringBoundaries(EquivalenceSeeds seeds)
    {
        var values = seeds.Texts.Append("").Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToList();
        var unseen = "__trulic_unseen";
        while (values.Contains(unseen, StringComparer.Ordinal)) unseen += "_";
        values.Add(unseen);
        return values.Cast<object>().ToArray();
    }

    private static List<object> EquivalenceBoundaries(string type, IReadOnlyList<BoundCheck> checks,
        EquivalenceSeeds? seeds)
    {
        var values = BoundariesFor(type, checks).ToList();
        if (seeds is null || !Generators.ContainsKey(type)) return values;
        foreach (var number in seeds.Numbers)
        {
            foreach (var signed in new[] { number, -number })
            foreach (var offset in new[] { -1, 0, 1 })
            {
                if (NumberOf(type, signed + offset) is not { } drawn) continue;
                if (!values.Contains(drawn)) values.Add(drawn);
            }
        }
        return values;
    }

    /// <summary>The value of a built-in type that equals <paramref name="number"/>, or null when the type has none.</summary>
    private static object? NumberOf(string type, Trulic.Runtime.Rational number)
    {
        if (Generators[type].Domain is { } domain && (number < domain.Min || number > domain.Max)) return null;
        try
        {
            return type switch
            {
                "Integer" => new BigInteger(number.ToIntegerExact()),
                "Decimal" => number.ToDecimalExact(),
                "Rational" => number,
                _ => null,
            };
        }
        catch (Exception inexact) when (inexact is InvalidOperationException or OverflowException) { return null; }
    }

    internal static EquivalenceAssessment SampleEquivalence(
        BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
        EquivalenceSeeds seeds, ulong seed, int count, CancellationToken cancellationToken,
        Action? sampleStarted = null, string? aliasOwner = null, bool reuse = true,
        Compiler.CoreIr.Evaluation.CoreProgram? originalProgram = null,
        Compiler.CoreIr.Evaluation.CoreProgram? candidateProgram = null)
    {
        var attempted = 0;
        var compared = 0;
        var excluded = 0;
        var lost = 0;
        var required = 0;
        string? untried = null;
        var sampleInputs = new List<string>(count);
        EquivalenceSamplingEvidence Evidence(string? detail = null) =>
            new(seed, count, attempted, compared, excluded, lost, required,
                untried is null && required > 0 && attempted >= required, detail ?? untried,
                BoundaryInputs: sampleInputs.Take(required).ToArray(),
                InputDigest: Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(sampleInputs)))),
                ParameterDomains: original.Parameters.Select(parameter => parameter.Name + ": " + parameter.Type.Spelling).ToArray());
        EquivalenceAssessment Refused(string detail) => EquivalenceAssessment.Refused("TRULIC3006", detail)
            with { Sampling = Evidence(detail) };
        void RecordLostAttempt()
        {
            var classified = compared + excluded + lost;
            if (attempted == classified && attempted < count) attempted++;
            if (attempted > classified) lost++;
        }
        var inputs = InputsOf(original);
        try
        {
            sampleStarted?.Invoke();
            var sides = new EvaluatedSides(
                original, candidate, originalHir, candidateHir, aliasOwner, cancellationToken, reuse,
                originalProgram, candidateProgram, needBranchSites: false);
            var axes = new Axis[inputs.Length];
            for (var i = 0; i < inputs.Length; i++)
            {
                if (DomainOf(inputs[i], originalHir, seeds, targets: null) is not { Values.Length: > 0 } axis)
                    return Refused($"equivalence sampling cannot draw `{inputs[i].Name}`: no generator exists yet for a value of type `{inputs[i].Type?.Name.Format()}`");
                axes[i] = axis;
            }
            // Every boundary appears in its position before the cross and the random fill. Half of the budget bounds them.
            var share = Math.Max(1, (count / 2 - 1) / axes.Length);
            var boundaries = axes.Select(axis => axis.Values.Take(share).ToArray()).ToArray();
            required = 1 + boundaries.Sum(axis => axis.Length);
            var written = 1 + axes.Sum(axis => axis.Values.Length);
            if (written > required) untried = $"the {count}-case budget tries {required} of {written} boundary assignments";
            if (required > count) return Refused($"the {count}-case budget cannot cover {required} required boundary assignments");
            var schedule = new List<object[]> { boundaries.Select(axis => axis[0]).ToArray() };
            for (var axis = 0; axis < boundaries.Length; axis++)
            foreach (var value in boundaries[axis])
            {
                var tuple = boundaries.Select(values => values[0]).ToArray();
                tuple[axis] = value;
                schedule.Add(tuple);
            }
            long cross = 1;
            foreach (var axis in boundaries) cross = Math.Min(count + 1L, cross * axis.Length);
            if (cross + schedule.Count <= count)
            {
                for (var cell = 0; cell < cross; cell++)
                {
                    var offset = cell;
                    var tuple = new object[boundaries.Length];
                    for (var axis = 0; axis < boundaries.Length; axis++)
                    {
                        tuple[axis] = boundaries[axis][offset % boundaries[axis].Length];
                        offset /= boundaries[axis].Length;
                    }
                    schedule.Add(tuple);
                }
            }
            var random = new Random(unchecked((int)(seed ^ (seed >> 32))));
            var observe = VerificationWork.Current.Value?.StartComparison();
            var paramCount = inputs.Length;
            var paramNames = inputs.Select(input => input.Name).ToArray();
            var cachedText = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
            foreach (var axis in boundaries)
                foreach (var value in axis)
                    cachedText.TryAdd(value, EquivalenceInputText(value));
            var inputLine = new System.Text.StringBuilder(64);
            for (; attempted < count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tuple = attempted < schedule.Count ? schedule[attempted] : DrawTuple(axes, random, retry: false);
                attempted++;
                inputLine.Clear();
                for (var i = 0; i < paramCount; i++)
                {
                    if (i > 0) inputLine.Append(", ");
                    var item = tuple[i];
                    var rendered = item is not null && cachedText.TryGetValue(item, out var hit)
                        ? hit
                        : EquivalenceInputText(item);
                    inputLine.Append(paramNames[i]).Append(" = ").Append(rendered);
                }
                sampleInputs.Add(inputLine.ToString());
                if (!Admits(axes, tuple))
                { excluded++; continue; }
                observe?.Invoke(tuple);
                var left = sides.Original(tuple, attempted);
                var right = sides.Candidate(tuple, attempted);
                if (left.Kind == SubjectOutcomeKind.Unknown || right.Kind == SubjectOutcomeKind.Unknown)
                { lost++; return Refused(UnknownComparison(left, right)); }
                compared++;
                if (SameOutcome(left, right)) continue;
                var arguments = new Dictionary<string, object>(paramCount, StringComparer.Ordinal);
                for (var i = 0; i < paramCount; i++)
                    arguments[paramNames[i]] = tuple[i];
                var witness = original.Parameters.Any(parameter =>
                    EquivalenceWitness.Literal(arguments[parameter.Name], parameter.Type, originalHir.Analysis) is null) ? FormatAssignment(arguments)
                    : EquivalenceWitness.Describe(original, originalHir.Analysis, arguments);
                return EquivalenceAssessment.Disproved(witness) with
                {
                    Sampling = Evidence(),
                    Arguments = arguments,
                    ArgumentsComplete = true,
                    EvidenceKind = EquivalenceEvidenceKind.DistinguishedAtInput,
                };
            }
            if (compared == 0 || lost > 0) return Refused("equivalence sampling lost inputs or compared no inputs");
            return new EquivalenceAssessment(EquivalenceVerdict.Refused,
                DiagnosticCode: DiagnosticCodes.ProofRefusedNonExactOperation,
                Cause: $"no difference found on {compared} of {count} sampled inputs (seed {seed}); equivalence remains unresolved",
                Sampling: Evidence(), EvidenceKind: EquivalenceEvidenceKind.NoDifferenceFound);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        {
            RecordLostAttempt();
            return Refused($"equivalence execution stopped: {exception.Message}")
                with
                {
                    Reason = VerificationFailureReason.OperationalResourceFailure,
                    EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
                };
        }
        catch (Exception exception)
        {
            RecordLostAttempt();
            return Refused($"equivalence sampling stopped: {CoreEvaluationRefusal.Told(exception)}");
        }
    }

    private static string UnknownComparison(SubjectOutcome left, SubjectOutcome right)
    {
        var details = new[] { left, right }
            .Where(outcome => outcome.Kind == SubjectOutcomeKind.Unknown && outcome.Value is not null)
            .Select(outcome => outcome.Value!.ToString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal);
        return "equivalence interpreter cannot compare: " + string.Join("; ", details);
    }

    internal static ReplayResult ReplayEquivalence(
        BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
        IReadOnlyDictionary<string, object> arguments, int? editedCheck, string? aliasOwner = null,
        Compiler.CoreIr.Evaluation.CoreProgram? originalProgram = null,
        Compiler.CoreIr.Evaluation.CoreProgram? candidateProgram = null)
    {
        var shown = FormatAssignment(new Dictionary<string, object>(arguments, StringComparer.Ordinal));
        try
        {
            var sides = new EvaluatedSides(
                original, candidate, originalHir, candidateHir, aliasOwner, CancellationToken.None,
                reuse: false, originalProgram, candidateProgram, needBranchSites: false);
            var inputs = InputsOf(original);
            var tuple = new object[inputs.Length];
            for (var i = 0; i < inputs.Length; i++)
            {
                if ((arguments.TryGetValue(inputs[i].Name, out var given) ? given : DefaultOf(inputs[i])) is not { } value)
                    return new(ReplayKind.Unknown, $"no input for {inputs[i].Name}");
                if (DomainOf(inputs[i], originalHir, EquivalenceSeeds.None, targets: null) is not { } axis)
                    return new(ReplayKind.Unknown, $"cannot validate the input type of {inputs[i].Name}");
                if (!Admits(axis, value))
                    return new(ReplayKind.OutsideDomain, $"{inputs[i].Name} fails its type's checks; {shown}");
                tuple[i] = value;
            }
            SubjectOutcome left, right;
            if (editedCheck is { } index)
            {
                for (var earlier = 0; earlier < index; earlier++)
                    if (sides.OriginalCondition(earlier, arguments) is not { Kind: SubjectOutcomeKind.Returned, Value: true })
                        return new(ReplayKind.OutsideDomain, $"an earlier check refuses {shown}");
                left = sides.OriginalCondition(index, arguments);
                right = sides.CandidateCondition(index, arguments);
            }
            else
            {
                left = sides.Original(tuple);
                right = sides.Candidate(tuple);
            }
            if (left.Kind == SubjectOutcomeKind.Unknown || right.Kind == SubjectOutcomeKind.Unknown)
                return new(ReplayKind.Unknown, $"the interpreter cannot compare them at {shown}: {left.Value}; {right.Value}");
            var leftKind = left.Value is VariantValue leftRejection
                ? RejectionKindOf(original, originalHir, aliasOwner, leftRejection.Union)
                : null;
            var rightKind = right.Value is VariantValue rightRejection
                ? RejectionKindOf(candidate, candidateHir, aliasOwner, rightRejection.Union)
                : null;
            var outcome = $"{shown}: the original {EquivalenceWitness.Observed(left, leftKind, aliasOwner)}, "
                + $"the variant {EquivalenceWitness.Observed(right, rightKind, aliasOwner)}";
            return SameOutcome(left, right)
                ? new(ReplayKind.Held, outcome, Original: left, Candidate: right)
                : new(ReplayKind.Falsified, outcome, Original: left, Candidate: right);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (OperationalReason(exception) is not null)
        { throw new EncoderResourceException(exception.Message); }
        catch (Exception exception)
        {
            return new(ReplayKind.Unknown, $"{CoreEvaluationRefusal.Told(exception)}; {shown}");
        }
    }

    internal static string? ValidatedEquivalenceRow(
        BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
        IReadOnlyDictionary<string, object> arguments, ReplayResult compared, string? aliasOwner)
    {
        if (compared.Original is not { } originalOutcome
            || RenderEquivalenceRow(original, originalHir, arguments, originalOutcome, aliasOwner) is not { } row
            || AnalyzeEquivalenceRow(row, original, originalHir, aliasOwner) is not { } originalRow
            || AnalyzeEquivalenceRow(row, candidate, candidateHir, aliasOwner) is not { } candidateRow)
            return null;
        return EvaluatedRowHolds(originalRow) == true && EvaluatedRowHolds(candidateRow) == false
                ? row
                : null;
    }

    /// <summary>The input of a row that states <paramref name="arguments"/>, or null when a value has no literal. A row
    /// supplies the default of a capability that it does not name.</summary>
    internal static string? RowInputs(
        BoundFunctionDecl function, ModuleAnalysis analysis, IReadOnlyDictionary<string, object> arguments)
    {
        var inputs = function.Parameters.Select(parameter => arguments.TryGetValue(parameter.Name, out var value)
            ? EquivalenceWitness.Literal(value, parameter.Type, analysis)
            : null).ToList();
        foreach (var slot in InputsOf(function).Where(slot => slot.Capability))
            if (arguments.TryGetValue(slot.Name, out var held) && !held.Equals(DefaultOf(slot)))
                inputs.Add(HostScalar.Of(held) is { } scalar ? $"{slot.Name}: {scalar.Literal(held)}" : null);
        return inputs.Contains(null) ? null : $"({string.Join(", ", inputs)})";
    }

    private static string? RenderEquivalenceRow(
        BoundFunctionDecl function, BoundModule hir, IReadOnlyDictionary<string, object> arguments,
        SubjectOutcome outcome, string? aliasOwner)
    {
        var analysis = hir.Analysis;
        if (RowInputs(function, analysis, arguments) is not { } tuple) return null;
        if (outcome is { Kind: SubjectOutcomeKind.Returned } returned)
            return EquivalenceWitness.Pattern(returned.Value, function.ReturnType.Type ?? function.ReturnType.Bind(analysis), analysis) is { } fields ? $"{tuple} is {fields}"
                : EquivalenceWitness.Literal(returned.Value, function.ReturnType, analysis) is { } expected ? $"{tuple} == {expected}" : null;
        if (outcome is not { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue rejected }) return null;
        var kind = RejectionKindOf(function, hir, aliasOwner, rejected.Union);
        return EquivalenceWitness.SourceRejection(rejected, kind, analysis, aliasOwner) is { } spelling
            ? $"{tuple} rejects {spelling}"
            : null;
    }

    private sealed record AnalyzedEquivalenceRow(
        BoundFunctionDecl Function, BoundModule Hir, string Owner, string Block, bool OwnedByAlias);

    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRow(
        string row, BoundFunctionDecl function, BoundModule hir, string? aliasOwner)
    {
        var module = hir.Syntax;
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return null;
        return AnalyzeEquivalenceRowFromSyntax(row, function, hir, aliasOwner, module, tree, syntax);
    }

    /// <summary><paramref name="module"/> with <paramref name="row"/> in a verify block of its own, last in the function
    /// or the type alias <paramref name="ownerName"/>. <c>RowStart</c> is the offset of the row in the new text.</summary>
    internal static (ParsedModule Module, string Label, int InsertOffset, int InsertedLength, int RowStart)? WithRow(
        ParsedModule module, string ownerName, bool ownedByAlias, string row)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return null;
        DeclarationSyntax? owner = !ownedByAlias
            ? syntax.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(decl => string.Equals(decl.Name, ownerName, StringComparison.Ordinal))
            : syntax.Declarations.OfType<TypeAliasDeclarationSyntax>()
                .FirstOrDefault(decl => string.Equals(decl.Name, ownerName, StringComparison.Ordinal));
        if (owner is null) return null;

        var label = PickNoncollidingEquivalenceLabel(syntax, owner, ownerName, ownedByAlias);
        // A function's verification goes last inside its body (ADR-0073).
        var insertOffset = owner switch
        {
            FunctionDeclarationSyntax { Body: { } body } => body.Node.LastToken() is { Kind: TokenKind.RBrace } close ? close.Span.Start : -1,
            FunctionDeclarationSyntax fn => fn.Node.Span.End,
            TypeAliasDeclarationSyntax alias => alias.Node.Span.End,
            _ => -1,
        };
        if (insertOffset < 0) return null;

        var opening = $"\n verify \"{label}\" {{ ";
        var inserted = $"{opening}{row} }}\n";
        var editedText = TextChange.Apply(tree.Text, [TextChange.Insert(insertOffset, inserted)]);
        var (parsed, _) = TrulicParser.TryParseByGrammar(editedText);
        if (parsed?.SyntaxTree is not { } editedTree || ModuleSyntax.Of(editedTree) is not { } editedSyntax)
            return null;
        if (!HasSingleRowVerifyBlock(editedSyntax, ownerName, label, ownedByAlias))
            return null;
        if (!string.Equals(parsed.Name, module.Name, StringComparison.Ordinal)
            || !parsed.ImplPaths.SequenceEqual(module.ImplPaths, StringComparer.Ordinal))
            parsed = parsed with { Name = module.Name, ImplPaths = module.ImplPaths };
        return (parsed, label, insertOffset, inserted.Length, insertOffset + opening.Length);
    }

    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRowFromSyntax(
        string row, BoundFunctionDecl function, BoundModule hir, string? aliasOwner,
        ParsedModule module, SyntaxTree tree, ModuleSyntax syntax)
    {
        var ownerName = aliasOwner ?? function.Name;
        if (WithRow(module, ownerName, aliasOwner is not null, row) is not var (parsed, label, insertOffset, insertedLength, _))
            return null;
        var editedTree = parsed.SyntaxTree!;
        var checkedModule = parsed;

        var baseScope = hir.Analysis.BuiltOver.Select(visible => visible.Name == module.Name ? module : visible).ToArray();
        var checkedScope = baseScope.Select(visible => visible.Name == module.Name ? checkedModule : visible).ToArray();
        var existingErrors = SemanticAnalyzer.AnalyzeComponent(baseScope).ModuleDiagnostics
            .Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(report => ShiftDiagnostic(report, module.Name, tree, editedTree, insertOffset, insertedLength))
            .ToArray();
        var result = SemanticAnalyzer.AnalyzeComponent(checkedScope);
        var candidateErrors = result.ModuleDiagnostics
            .Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (IntroducesModuleDiagnostic(existingErrors, candidateErrors)) return null;

        var checkedResultModule = result.Modules.Single(visible => visible.Name == module.Name);
        var checkedHir = EngineModules.Bind(checkedResultModule, result.Modules);
        var checkedFunction = aliasOwner is null
            ? checkedHir.Declaration<BoundFunctionDecl>(function.Name)
            : function;
        if (checkedFunction is null) return null;
        return new(checkedFunction, checkedHir, ownerName, label, aliasOwner is not null);
    }

    private static string PickNoncollidingEquivalenceLabel(
        ModuleSyntax syntax, DeclarationSyntax owner, string ownerName, bool ownedByAlias)
    {
        var ownerLabels = new HashSet<string>(StringComparer.Ordinal);
        switch (owner)
        {
            case FunctionDeclarationSyntax fn:
                foreach (var block in fn.VerifyBlocks)
                    if (block.Name is { } name) ownerLabels.Add(name);
                foreach (var block in fn.ForallBlocks)
                    if (block.Name is { } name) ownerLabels.Add(name);
                break;
            case TypeAliasDeclarationSyntax alias:
                foreach (var block in alias.VerifyBlocks)
                    if (block.Name is { } name) ownerLabels.Add(name);
                break;
        }

        var usedEntries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in syntax.Declarations)
        {
            switch (declaration)
            {
                case FunctionDeclarationSyntax fn:
                {
                    var name = fn.Name ?? "";
                    foreach (var block in fn.VerifyBlocks)
                        AddRowEntries(usedEntries, block.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, block.Name ?? "", i, n));
                    foreach (var block in fn.ForallBlocks)
                        usedEntries.Add(VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, block.Name ?? ""));
                    break;
                }
                case TypeAliasDeclarationSyntax alias:
                {
                    var name = alias.Name ?? "";
                    foreach (var block in alias.VerifyBlocks)
                        AddRowEntries(usedEntries, block.Assertions.Count, (i, n) => VerifyEntryNaming.AliasEntryName(name, block.Name ?? "", i, n));
                    break;
                }
                case RecordDeclarationSyntax { Transitions: { } transitions } record:
                {
                    var name = record.Name ?? "";
                    foreach (var block in transitions.VerifyBlocks)
                        AddRowEntries(usedEntries, block.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, block.Name ?? "", i, n));
                    foreach (var block in transitions.ForallBlocks)
                        usedEntries.Add(VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, block.Name ?? ""));
                    break;
                }
                case UnionDeclarationSyntax { Transitions: { } transitions } union:
                {
                    var name = union.Name ?? "";
                    foreach (var block in transitions.VerifyBlocks)
                        AddRowEntries(usedEntries, block.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, block.Name ?? "", i, n));
                    foreach (var block in transitions.ForallBlocks)
                        usedEntries.Add(VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, block.Name ?? ""));
                    break;
                }
            }
        }

        for (var suffix = 1; ; suffix++)
        {
            var label = $"equivalence candidate {suffix}";
            if (ownerLabels.Contains(label)) continue;
            var entry = ownedByAlias
                ? VerifyEntryNaming.AliasEntryName(ownerName, label, 0, 1)
                : VerifyEntryNaming.EntryName(ownerName, label, 0, 1);
            if (!usedEntries.Contains(entry))
                return label;
        }
    }

    private static void AddRowEntries(HashSet<string> entries, int count, Func<int, int, string> name)
    {
        for (var i = 0; i < count; i++)
            entries.Add(name(i, count));
    }

    private static bool HasSingleRowVerifyBlock(ModuleSyntax syntax, string ownerName, string label, bool ownedByAlias)
    {
        if (ownedByAlias)
        {
            var alias = syntax.Declarations.OfType<TypeAliasDeclarationSyntax>()
                .FirstOrDefault(decl => string.Equals(decl.Name, ownerName, StringComparison.Ordinal));
            return alias?.VerifyBlocks.FirstOrDefault(block => string.Equals(block.Name, label, StringComparison.Ordinal))
                is { Assertions.Count: 1 };
        }
        var function = syntax.Declarations.OfType<FunctionDeclarationSyntax>()
            .FirstOrDefault(decl => string.Equals(decl.Name, ownerName, StringComparison.Ordinal));
        return function?.VerifyBlocks.FirstOrDefault(block => string.Equals(block.Name, label, StringComparison.Ordinal))
            is { Assertions.Count: 1 };
    }

    private static ModuleDiagnostic ShiftDiagnostic(
        ModuleDiagnostic report, string editedModuleName, SyntaxTree oldTree, SyntaxTree newTree,
        int insertOffset, int insertedLength)
    {
        if (!string.Equals(report.ModuleName, editedModuleName, StringComparison.Ordinal))
            return report;
        var offset = oldTree.GetOffset(report.Diagnostic.Location);
        if (offset < insertOffset)
            return report;
        return report with
        {
            Diagnostic = report.Diagnostic with { Location = newTree.GetLocation(offset + insertedLength) },
        };
    }

    private static bool IntroducesModuleDiagnostic(ModuleDiagnostic[] existing, ModuleDiagnostic[] candidate)
    {
        var counts = existing
            .GroupBy(report => (report.ModuleName, report.Diagnostic.Code, report.Diagnostic.Message, report.Diagnostic.Location))
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var report in candidate)
        {
            var key = (report.ModuleName, report.Diagnostic.Code, report.Diagnostic.Message, report.Diagnostic.Location);
            if (!counts.TryGetValue(key, out var count) || count == 0) return true;
            counts[key] = count - 1;
        }
        return false;
    }

    internal static RejectionKind? RejectionKindOf(
        BoundFunctionDecl function, BoundModule hir, string? aliasOwner, string identity)
    {
        var analysis = hir.Analysis;
        if (aliasOwner is null)
            return function.ChannelsIn(analysis.RejectionDomains).Kinds
                .FirstOrDefault(kind => string.Equals(kind.Identity, identity, StringComparison.Ordinal));
        if (hir.Declaration<BoundTypeAliasDecl>(aliasOwner) is not { } owner)
            return null;
        var scope = RejectionScope.For(hir.Syntax, analysis.VisibleModules.ToList());
        return AliasRejectionKinds.ChainOf(owner, hir)
            .SelectMany(pair => pair.Alias.Checks.Select(check =>
                AliasRejectionKinds.KindOf(check, pair.Module, pair.Alias, scope)))
            .OfType<RejectionKind>()
            .FirstOrDefault(kind => string.Equals(kind.Identity, identity, StringComparison.Ordinal));
    }

    internal static bool AdmitsEquivalenceInput(
        BoundFunctionDecl context, BoundTypeRef type, object value, BoundModule hir)
    {
        var bound = type.Type ?? type.Bind(hir.Analysis);
        if (bound is null) return false;
        return Domain(bound, hir, 0, EquivalenceSeeds.None, context.Name, targets: null) is { } axis && Admits(axis, value);
    }

    private static bool Admits(Axis axis, object value) => axis.Fits(value) && axis.Admits?.Invoke(value) != false;

    private static bool Admits(Axis[] axes, object[] tuple)
    {
        for (var i = 0; i < axes.Length; i++)
            if (!Admits(axes[i], tuple[i])) return false;
        return true;
    }

    internal enum SubjectOutcomeKind { Returned, Rejected, Faulted, Unknown }
    internal readonly record struct SubjectOutcome(SubjectOutcomeKind Kind, object Value, string? Cause = null);

    internal static bool SameOutcome(SubjectOutcome left, SubjectOutcome right) =>
        left.Kind == right.Kind && ValueEquals(left.Value, right.Value, everyField: true);

    private static SubjectOutcome FailedObservation(Exception exception)
    {
        if (exception is OperationCanceledException) throw exception;
        if (OperationalReason(exception) is not null) throw new EncoderResourceException(exception.Message);
        return DefectOf(exception) is { } defect
            ? new(SubjectOutcomeKind.Faulted, defect.ToString(), ReplayObservation.FaultOf(exception))
            : new(SubjectOutcomeKind.Unknown, exception.Message);
    }
}
