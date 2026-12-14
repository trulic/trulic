using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private sealed record FiniteGen(IReadOnlyList<object> Values, IReadOnlyList<BoundCheck> Checks, bool FillStrings = false) : ValueGen
    {
        public override bool HasChecks => Checks.Count > 0;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Seeded equivalence samples are reproducible test inputs, not security values.")]
    private static string RandomEquivalenceText(Random random) =>
        new(Enumerable.Range(0, random.Next(1, 13)).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray());

    private static string EquivalenceInputText(object? value) => value switch
    {
        string text => System.Text.Json.JsonSerializer.Serialize(text),
        RecordValue record => record.TypeName + " { " + string.Join(", ", record.Fields.Select(field => field.Key + ": " + EquivalenceInputText(field.Value))) + " }",
        _ => Show(value),
    };

    private static object[] StringBoundaries(IReadOnlyList<BoundLiteral> literals)
    {
        var values = literals.Where(literal => literal.Kind == LiteralKind.String)
            .Select(literal => literal.Value).Append("").Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToList();
        var unseen = "__trulic_unseen";
        while (values.Contains(unseen, StringComparer.Ordinal)) unseen += "_";
        values.Add(unseen);
        return values.Cast<object>().ToArray();
    }

    private static List<object> EquivalenceBoundaries(string type, IReadOnlyList<BoundCheck> checks,
        IReadOnlyList<BoundLiteral>? literals)
    {
        var values = BoundariesFor(type, checks).ToList();
        if (literals is null || !Generators.TryGetValue(type, out var generator)) return values;
        foreach (var literal in literals.Where(literal => literal.Kind is LiteralKind.Integer or LiteralKind.Decimal))
        {
            var number = Trulic.Runtime.Rational.ParseExact(literal.Value);
            foreach (var signed in new[] { number, -number })
            foreach (var offset in new[] { -1, 0, 1 })
            {
                var value = signed + offset;
                if (generator.Domain is { } domain && (value < domain.Min || value > domain.Max)) continue;
                object drawn;
                try
                {
                    drawn = type switch
                    {
                        "Integer" => new BigInteger(value.ToIntegerExact()),
                        "Decimal" => value.ToDecimalExact(),
                        "Rational" => value,
                        _ => throw new InvalidOperationException("unsupported numeric sampling boundary"),
                    };
                }
                catch (InvalidOperationException) { continue; }
                catch (OverflowException) { continue; }
                if (!values.Contains(drawn)) values.Add(drawn);
            }
        }
        return values;
    }

    private static IReadOnlyList<object> EquivalenceValues(ValueGen gen) => gen switch
    {
        ScalarGen scalar => scalar.Boundaries,
        FiniteGen finite => finite.Values,
        RecordGen record => RecordBoundaries(record),
        _ => [],
    };

    private static List<object> RecordBoundaries(RecordGen record)
    {
        var axes = record.Fields.Select(field => EquivalenceValues(field.Gen)).ToArray();
        if (axes.Any(axis => axis.Count == 0)) return [];
        var values = new List<object>();
        for (var field = 0; field < axes.Length; field++)
        foreach (var value in axes[field])
        {
            var fields = record.Fields.Select((slot, index) => (slot.Name, Value: index == field ? value : axes[index][0]))
                .ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
            values.Add(new RecordValue(record.TypeName, fields, record.EqualityFields));
        }
        return values;
    }

    internal static EquivalenceAssessment SampleEquivalence(
        BoundFunctionDecl original, BoundFunctionDecl candidate, BoundModule originalHir, BoundModule candidateHir,
        IReadOnlyList<BoundLiteral> literals, ulong seed, int count, CancellationToken cancellationToken,
        Action? sampleStarted = null, string? aliasOwner = null)
    {
        var attempted = 0;
        var compared = 0;
        var excluded = 0;
        var lost = 0;
        var required = 0;
        var sampleInputs = new List<string>();
        EquivalenceSamplingEvidence Evidence(string? detail = null) =>
            new(seed, count, attempted, compared, excluded, lost, required, required > 0 && attempted >= required, detail,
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
        try
        {
            sampleStarted?.Invoke();
            var sides = new EvaluatedSides(original, candidate, originalHir, candidateHir, aliasOwner, cancellationToken);
            var generators = new List<ValueGen>();
            foreach (var parameter in original.Parameters)
            {
                var boundType = parameter.Type.Type ?? parameter.Type.Bind(originalHir.Analysis);
                var built = boundType is { } type
                    ? GenFor(type, originalHir, 0, literals) : (Gen: null, WhyNot: "unresolved parameter type");
                if (built.Gen is null) return Refused($"equivalence sampling cannot draw `{parameter.Name}`: {built.WhyNot}");
                generators.Add(built.Gen);
            }
            var boundaries = generators.Select(EquivalenceValues).ToArray();
            if (boundaries.Any(axis => axis.Count == 0)) return Refused("equivalence sampling has an unsupported boundary domain");
            // Every boundary appears in each position before the optional cross and random fill.
            required = 1 + boundaries.Sum(axis => axis.Count);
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
            foreach (var axis in boundaries) cross = Math.Min(count + 1L, cross * axis.Count);
            if (cross + schedule.Count <= count)
            {
                for (var cell = 0; cell < cross; cell++)
                {
                    var offset = cell;
                    var tuple = new object[boundaries.Length];
                    for (var axis = 0; axis < boundaries.Length; axis++)
                    {
                        tuple[axis] = boundaries[axis][offset % boundaries[axis].Count];
                        offset /= boundaries[axis].Count;
                    }
                    schedule.Add(tuple);
                }
            }
            var random = new Random(unchecked((int)(seed ^ (seed >> 32))));
            for (; attempted < count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var budget = RecordDrawBudget;
                var tuple = attempted < schedule.Count ? schedule[attempted]
                    : generators.Select(gen => DrawValue(gen, random, sides.Admits, ref budget)).ToArray();
                attempted++;
                sampleInputs.Add(string.Join(", ", original.Parameters.Select((parameter, index) => parameter.Name + " = " + EquivalenceInputText(tuple[index]))));
                if (tuple.Any(value => value is null)) { lost++; continue; }
                var arguments = original.Parameters.Select((parameter, index) => (parameter.Name, Value: tuple[index]!))
                    .ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
                if (!generators.Select((gen, index) => sides.Admits(gen, tuple[index]!)).All(valid => valid))
                { excluded++; continue; }
                var left = sides.Original(arguments);
                var right = sides.Candidate(arguments);
                if (left.Kind == SubjectOutcomeKind.Unknown || right.Kind == SubjectOutcomeKind.Unknown)
                { lost++; return Refused(UnknownComparison(left, right)); }
                compared++;
                if (SameOutcome(left, right)) continue;
                var inputs = original.Parameters.Select(parameter =>
                    EquivalenceWitness.Literal(arguments[parameter.Name], parameter.Type, originalHir.Analysis)).ToArray();
                var witness = inputs.Any(input => input is null) ? FormatAssignment(arguments)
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
            return new EquivalenceAssessment(EquivalenceVerdict.EquivalentBySampling,
                DiagnosticCode: "TRULIC3006", Cause: $"equivalent on {compared} sampled inputs; seed {seed}", Sampling: Evidence(),
                EvidenceKind: EquivalenceEvidenceKind.SampledEquivalent);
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
            return Refused($"equivalence sampling stopped: {exception.GetType().Name}: {exception.Message}");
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
        IReadOnlyDictionary<string, object> arguments, int? editedCheck, string? aliasOwner = null)
    {
        var shown = FormatAssignment(new Dictionary<string, object>(arguments, StringComparer.Ordinal));
        try
        {
            var sides = new EvaluatedSides(original, candidate, originalHir, candidateHir, aliasOwner, CancellationToken.None);
            foreach (var parameter in original.Parameters)
            {
                var paramType = parameter.Type.Type ?? parameter.Type.Bind(originalHir.Analysis);
                if (!arguments.TryGetValue(parameter.Name, out var value)
                    || paramType is not { } type)
                    return new(ReplayKind.Unknown, $"no input for {parameter.Name}");
                var generator = GenFor(type, originalHir, 0, []);
                if (generator.Gen is null)
                    return new(ReplayKind.Unknown, $"cannot validate the input type of {parameter.Name}");
                if (!sides.Admits(generator.Gen, value))
                    return new(ReplayKind.OutsideDomain, $"{parameter.Name} fails its type's checks; {shown}");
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
                left = sides.Original(arguments);
                right = sides.Candidate(arguments);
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
            return new(ReplayKind.Unknown, $"{exception.GetType().Name}: {exception.Message}; {shown}");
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

    private static string? RenderEquivalenceRow(
        BoundFunctionDecl function, BoundModule hir, IReadOnlyDictionary<string, object> arguments,
        SubjectOutcome outcome, string? aliasOwner)
    {
        var analysis = hir.Analysis;
        var inputs = function.Parameters.Select(parameter => arguments.TryGetValue(parameter.Name, out var value)
            ? EquivalenceWitness.Literal(value, parameter.Type, analysis)
            : null).ToArray();
        if (inputs.Any(input => input is null)) return null;
        var tuple = "(" + string.Join(", ", inputs) + ")";
        if (outcome is { Kind: SubjectOutcomeKind.Returned } returned
            && EquivalenceWitness.Literal(returned.Value, function.ReturnType, analysis) is { } expected)
            return $"{tuple} == {expected}";
        if (outcome is not { Kind: SubjectOutcomeKind.Rejected, Value: VariantValue rejected }) return null;
        var kind = RejectionKindOf(function, hir, aliasOwner, rejected.Union);
        return EquivalenceWitness.SourceRejection(rejected, kind, analysis, aliasOwner) is { } spelling
            ? $"{tuple} rejects {spelling}"
            : null;
    }

    private sealed record AnalyzedEquivalenceRow(
        BoundFunctionDecl Function, BoundModule Hir, string Owner, string Block, bool OwnedByAlias);

    private static bool HasCurrentSyntaxTree(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)));

    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRow(
        string row, BoundFunctionDecl function, BoundModule hir, string? aliasOwner)
    {
        var module = hir.Syntax;
        if (HasCurrentSyntaxTree(module) && ModuleSyntax.Of(module.SyntaxTree!) is { } syntax)
            return AnalyzeEquivalenceRowFromSyntax(row, function, hir, aliasOwner, module, module.SyntaxTree!, syntax);
        return AnalyzeEquivalenceRowFromAst(row, function, hir, aliasOwner, module);
    }

    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRowFromSyntax(
        string row, BoundFunctionDecl function, BoundModule hir, string? aliasOwner,
        ModuleDecl module, SyntaxTree tree, ModuleSyntax syntax)
    {
        DeclarationSyntax? owner = aliasOwner is null
            ? syntax.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(decl => string.Equals(decl.Name, function.Name, StringComparison.Ordinal))
            : syntax.Declarations.OfType<TypeAliasDeclarationSyntax>()
                .FirstOrDefault(decl => string.Equals(decl.Name, aliasOwner, StringComparison.Ordinal));
        if (owner is null) return null;

        var ownerName = aliasOwner ?? function.Name;
        var ownedByAlias = aliasOwner is not null;
        var label = PickNoncollidingEquivalenceLabel(syntax, owner, ownerName, ownedByAlias);
        var insertOffset = owner switch
        {
            FunctionDeclarationSyntax { Body: { } body } => body.Node.Span.Start,
            FunctionDeclarationSyntax fn => fn.Node.Span.End,
            TypeAliasDeclarationSyntax alias => alias.Node.Span.End,
            _ => -1,
        };
        if (insertOffset < 0) return null;

        var inserted = $" verify \"{label}\" {{ {row} }} ";
        var editedText = TextChange.Apply(tree.Text, [TextChange.Insert(insertOffset, inserted)]);
        var (parsed, _) = TrulicParser.TryParseByGrammar(editedText);
        if (parsed?.SyntaxTree is not { } editedTree || ModuleSyntax.Of(editedTree) is not { } editedSyntax)
            return null;
        if (!HasSingleRowVerifyBlock(editedSyntax, ownerName, label, ownedByAlias))
            return null;

        var checkedModule = parsed;
        if (!string.Equals(checkedModule.Name, module.Name, StringComparison.Ordinal)
            || !checkedModule.ImplPaths.SequenceEqual(module.ImplPaths, StringComparer.Ordinal))
        {
            checkedModule = checkedModule with { Name = module.Name, ImplPaths = module.ImplPaths };
        }

        var baseScope = hir.Analysis.BuiltOver.Select(visible => visible.Name == module.Name ? module : visible).ToArray();
        var checkedScope = baseScope.Select(visible => visible.Name == module.Name ? checkedModule : visible).ToArray();
        var existingErrors = SemanticAnalyzer.Analyze(baseScope).ModuleDiagnostics
            .Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(report => ShiftDiagnostic(report, module.Name, tree, editedTree, insertOffset, inserted.Length))
            .ToArray();
        var result = SemanticAnalyzer.Analyze(checkedScope);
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
        return new(checkedFunction, checkedHir, ownerName, label, ownedByAlias);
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

    // Fallback when a module has no matching SyntaxTree (e.g. a grafted MutationTextEdit variant or AST-cloned test module).
    private static AnalyzedEquivalenceRow? AnalyzeEquivalenceRowFromAst(
        string row, BoundFunctionDecl function, BoundModule hir, string? aliasOwner, ModuleDecl module)
    {
        if (ParseEquivalenceRow(row) is not { } assertion) return null;
        AstNode? owner = aliasOwner is null
            ? hir.Declaration<BoundFunctionDecl>(function.Name)?.Syntax
            : hir.Declaration<BoundTypeAliasDecl>(aliasOwner)?.Syntax;
        if (owner is null) return null;
        var candidateBlock = NoncollidingEquivalenceBlock(assertion, owner, module);
        var checkedModule = module with
        {
            Declarations = ReplaceOwner(module, owner, WithVerifyBlock(owner, candidateBlock)),
        };
        var baseScope = hir.Analysis.BuiltOver.Select(visible => visible.Name == module.Name ? module : visible).ToArray();
        var checkedScope = baseScope.Select(visible => visible.Name == module.Name ? checkedModule : visible).ToArray();
        var existingErrors = SemanticAnalyzer.Analyze(baseScope).ModuleDiagnostics
            .Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var result = SemanticAnalyzer.Analyze(checkedScope);
        var candidateErrors = result.ModuleDiagnostics
            .Where(report => report.Diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (IntroducesModuleDiagnostic(existingErrors, candidateErrors)) return null;

        var checkedResultModule = result.Modules.Single(visible => visible.Name == module.Name);
        var checkedHir = EngineModules.Bind(checkedResultModule, result.Modules);
        var checkedFunction = aliasOwner is null
            ? checkedHir.Declaration<BoundFunctionDecl>(function.Name)
            : function;
        if (checkedFunction is null) return null;
        return new(checkedFunction, checkedHir, aliasOwner ?? function.Name, candidateBlock.Name, aliasOwner is not null);
    }

    private static VerifyAssertion? ParseEquivalenceRow(string row)
    {
        try
        {
            var module = TrulicParser.Parse($$"""
                module Trulic.Internal.EquivalenceRow
                pure Subject(): Integer
                  verify "candidate" { {{row}} }
                { return 0; }
                """);
            return module.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions.Single();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static VerifyBlock NoncollidingEquivalenceBlock(
        VerifyAssertion assertion, AstNode owner, ModuleDecl module)
    {
        var existing = VerifyLabelAnalyzer.Analyze(module);
        for (var suffix = 1; ; suffix++)
        {
            var block = new VerifyBlock($"equivalence candidate {suffix}", [assertion], [], assertion.Location);
            var candidate = module with
            {
                Declarations = ReplaceOwner(module, owner, WithVerifyBlock(owner, block)),
            };
            if (!IntroducesDiagnostic(existing, VerifyLabelAnalyzer.Analyze(candidate)))
                return block;
        }
    }

    private static AstNode WithVerifyBlock(AstNode owner, VerifyBlock block) => owner switch
    {
        FunctionDecl declaration => declaration with
            { VerifyBlocks = declaration.VerifyBlocks.Concat([block]).ToArray() },
        TypeAliasDecl declaration => declaration with
            { VerifyBlocks = declaration.VerifyBlocks.Concat([block]).ToArray() },
        _ => throw new InvalidOperationException("an equivalence row owner must be a function or alias"),
    };

    private static AstNode[] ReplaceOwner(ModuleDecl module, AstNode owner, AstNode replacement) =>
        module.Declarations.Select(declaration => ReferenceEquals(declaration, owner) ? replacement : declaration).ToArray();

    private static bool IntroducesDiagnostic(
        IReadOnlyList<Diagnostic> existing, IReadOnlyList<Diagnostic> candidate)
    {
        var counts = existing
            .GroupBy(diagnostic => (diagnostic.Code, diagnostic.Message, diagnostic.Location))
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var diagnostic in candidate)
        {
            var key = (diagnostic.Code, diagnostic.Message, diagnostic.Location);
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
        var generator = GenFor(bound, hir, 0, []);
        if (generator.Gen is null) return false;
        try
        {
            return new EvaluatedSides(context, context, hir, hir, aliasOwner: null, CancellationToken.None).Admits(generator.Gen, value);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }

    internal enum SubjectOutcomeKind { Returned, Rejected, Faulted, Unknown }
    internal readonly record struct SubjectOutcome(SubjectOutcomeKind Kind, object Value);

    private static bool SameOutcome(SubjectOutcome left, SubjectOutcome right) =>
        left.Kind == right.Kind && ValueEquals(left.Value, right.Value);

    private static SubjectOutcome FailedObservation(Exception exception)
    {
        if (exception is OperationCanceledException) throw exception;
        if (OperationalReason(exception) is not null) throw new EncoderResourceException(exception.Message);
        return DefectOf(exception) is { } defect
            ? new(SubjectOutcomeKind.Faulted, defect.ToString())
            : new(SubjectOutcomeKind.Unknown, exception.Message);
    }
}
