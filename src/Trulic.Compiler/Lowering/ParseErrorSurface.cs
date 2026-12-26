using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Lowering;

/// <summary>The errors the generated parser of one type can give: each path beside the codes it can carry, sorted.</summary>
internal sealed record ParseErrors(string Type, ImmutableArray<ParseErrorPath> Paths);

/// <summary>One path of an error, or with <paramref name="IsPattern"/> an ECMA regular expression for the paths that pass
/// through a list, a map or a type that holds itself.</summary>
internal sealed record ParseErrorPath(string Path, bool IsPattern, ImmutableArray<string> Codes);

/// <summary>Derives <see cref="ParseErrors"/> from the declarations that <c>ParserEmitter</c> emits a parser for (#352).
/// Each step here answers for the same step there.</summary>
internal sealed class ParseErrorSurface
{
    private const string MissingRequired = "MissingRequired";
    private const string InvalidFormat = "InvalidFormat";

    private readonly Dictionary<(string Module, string Name), (BoundModule Module, BoundDecl Declaration)> _declarations = [];
    private readonly Dictionary<BoundModule, CoreModule> _core = [];
    private readonly Dictionary<string, (ImmutableHashSet<string> Codes, bool Redacts)> _whole = new(StringComparer.Ordinal);
    private readonly TrulicProjectConfig _config;

    public ParseErrorSurface(IReadOnlyList<BoundModule> modules, TrulicProjectConfig config)
    {
        _config = config;
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
                if (declaration is BoundTypeAliasDecl or BoundRecordDecl or BoundUnionDecl or BoundErrorDecl or BoundEnumDecl
                    && !_declarations.ContainsKey((module.Name, declaration.Name)))
                    _declarations.Add((module.Name, declaration.Name), (module, declaration));
    }

    /// <summary>The errors of each type of <paramref name="module"/> that a host can parse. The errors of a generic type
    /// follow from its arguments, so it has none of its own.</summary>
    public ImmutableArray<ParseErrors> Of(BoundModule module) =>
    [
        .. module.Declarations
            .Where(declaration => declaration.Visibility != Visibility.Private && _declarations.TryGetValue((module.Name, declaration.Name), out var known)
                && ReferenceEquals(known.Declaration, declaration) && ParametersOf(declaration).IsEmpty)
            .Select(declaration => new ParseErrors(declaration.Name, Paths(new Walk(this, module).OfRoot(declaration)))),
    ];

    private static ImmutableArray<string> ParametersOf(BoundDecl declaration) => declaration switch
    {
        BoundRecordDecl record => record.TypeParameters,
        BoundUnionDecl union => union.TypeParameters,
        _ => [],
    };

    /// <summary>One step of an error path. <see cref="Below"/> stands for each path below the steps before it.</summary>
    private abstract record Step
    {
        public sealed record Field(string Name) : Step;
        public sealed record Index : Step;
        public sealed record Key : Step;
        public sealed record Below : Step;
    }

    private sealed record Error(ImmutableArray<Step> Path, string Code);

    private static ImmutableArray<ParseErrorPath> Paths(IReadOnlyCollection<Error> errors)
    {
        // Two patterns must not match one path, so a path below a recursive type joins the pattern of that type.
        var open = errors.Where(error => error.Path is [.., Step.Below]).Select(error => error.Path.RemoveAt(error.Path.Length - 1))
            .OrderBy(path => path.Length).ToList();
        ImmutableArray<Step> Owner(ImmutableArray<Step> path) =>
            open.FirstOrDefault(prefix => path.Take(prefix.Length).SequenceEqual(prefix)) is { IsDefault: false } owner
                ? owner.Add(new Step.Below()) : path;
        return
        [
            .. errors.GroupBy(error => Spelled(Owner(error.Path)))
                .Select(group => new ParseErrorPath(group.Key.Text, group.Key.IsPattern,
                    [.. group.Select(error => error.Code).Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal)]))
                .OrderBy(path => path.IsPattern).ThenBy(path => path.Path, StringComparer.Ordinal),
        ];
    }

    private static (string Text, bool IsPattern) Spelled(ImmutableArray<Step> path)
    {
        var isPattern = path.Any(step => step is not Step.Field);
        var text = new StringBuilder(isPattern ? "^" : "");
        foreach (var step in path)
            _ = step switch
            {
                Step.Field { Name: var name } => text.Append(text.Length <= (isPattern ? 1 : 0) ? "" : isPattern ? "\\." : ".").Append(name),
                Step.Index => text.Append("\\[[0-9]+\\]"),
                Step.Key => text.Append("\\[\"(?:[^\"\\\\]|\\\\[\"\\\\])*\"\\]"),
                _ => text.Append("(?:[.\\[][\\s\\S]*)?"),
            };
        return ((isPattern ? text.Append('$') : text).ToString(), isPattern);
    }

    private ImmutableHashSet<string> FieldsRead(BoundModule module, string record, int check)
    {
        if (!_core.TryGetValue(module, out var core))
            _core[module] = core = CoreLowerer.Lower(module);
        return core.DeclarationsOf<CoreRecordDecl>().First(declaration => declaration.Name == record).Checks[check].FieldsRead;
    }

    private sealed class Walk(ParseErrorSurface surface, BoundModule root)
    {
        private readonly HashSet<string> _open = new(StringComparer.Ordinal);

        public List<Error> OfRoot(BoundDecl declaration)
        {
            var type = BoundType.Made(declaration.Name, new BoundTypeIdentity.Declared(root.Name, declaration.Name), [], declaration.Location);
            var errors = Of(type);
            if (declaration is BoundTypeAliasDecl && !IsOptionAlias(type) || declaration is BoundEnumDecl)
                errors.Add(new([], MissingRequired));
            return errors;
        }

        public List<Error> Of(BoundType type) => [.. Declared(type, [], fromText: false)];

        /// <summary>Whether the walk met a value that <see cref="Redacted"/> cuts.</summary>
        public bool Redacts { get; private set; }

        /// <summary>A place that can also be absent or null.</summary>
        private IEnumerable<Error> Slot(BoundType? type, ImmutableArray<Step> path, bool redact) =>
            type is not null && (IsBuiltIn(type, "Option") || IsOptionAlias(type))
                ? Value(type, path, redact)
                : Value(type, path, redact).Prepend(new(path, MissingRequired));

        /// <summary>A value that is present. With <paramref name="fromText"/> it is the text of a map key.</summary>
        private IEnumerable<Error> Value(BoundType? type, ImmutableArray<Step> path, bool redact, bool fromText = false)
        {
            if (type is null) return [new(path, InvalidFormat)];
            if (IsBuiltIn(type, "Option") && type.TypeArguments is [var present])
                return Value(present, path, redact, fromText);
            if (IsBuiltIn(type, "List") && type.TypeArguments is [var element])
                return Slot(element, path.Add(new Step.Index()), redact).Prepend(new(path, InvalidFormat));
            if (IsBuiltIn(type, "Map") && type.TypeArguments is [var key, var value])
            {
                // An entry of a protected map reports at the map: its key is protected too.
                var entry = redact ? path : path.Add(new Step.Key());
                return Value(key, entry, redact, fromText: !IsStructured(key)).Concat(Slot(value, entry, redact)).Prepend(new(path, InvalidFormat));
            }
            if (surface.Find(type) is not null)
            {
                Redacts |= redact;
                return redact ? Declared(type, path, fromText).Select(Redacted) : Declared(type, path, fromText);
            }
            if (IsBuiltIn(type, "String") && fromText) return [];
            return IsBuiltIn(type, "Instant") ? [new(path, InvalidFormat), new(path, "MissingTimeZone")] : [new(path, InvalidFormat)];
        }

        /// <summary>The runtime cuts the path of an error of a protected value at the first map key.</summary>
        private static Error Redacted(Error error) =>
            error.Path.Select((step, i) => (step, i)).FirstOrDefault(at => at.step is Step.Key) is { step: not null, i: var key }
                ? error with { Path = error.Path.RemoveRange(key, error.Path.Length - key) } : error;

        private IEnumerable<Error> Declared(BoundType type, ImmutableArray<Step> path, bool fromText)
        {
            var (module, declaration) = surface.Find(type)!.Value;
            var instance = ConversionLattice.Key(type);
            if (!_open.Add(instance))
            {
                var (codes, redacts) = surface.Whole(type, root);
                foreach (var code in codes)
                {
                    var below = new Error(path.Add(new Step.Below()), code);
                    yield return below;
                    if (redacts) yield return Redacted(below);
                }
                yield break;
            }
            var substitutions = ModuleAnalysis.TypeSubstitutions(ParametersOf(declaration), type);
            BoundType? At(BoundTypeRef written) => written.Type is { } bound && substitutions.Count > 0
                ? root.Analysis.SubstituteTypeParameters(bound, module.Name, declaration.Name, substitutions) : written.Type;
            Step Wire(string field) => new Step.Field(surface._config.BoundaryFor(module.Name).WireName(field));
            bool IsProtected(BoundField field) => field.Tags.Any(tag => module.Analysis.RedactingTags.Contains(tag.Name));
            IEnumerable<Error> Fields(IEnumerable<BoundField> fields, ImmutableArray<Step> at) =>
                fields.SelectMany(field => Slot(At(field.Type), at.Add(Wire(field.Name)), IsProtected(field)));

            IEnumerable<Error> errors = declaration switch
            {
                BoundTypeAliasDecl alias => Value(alias.Base.Type, path, redact: false, fromText)
                    .Concat(alias.Checks.Select(check => new Error(path, check.Failure(alias.Name, alias.Base, allowInference: true).Code))),
                BoundEnumDecl => fromText ? [new(path, "UnknownEnumValue")] : [new(path, "UnknownEnumValue"), new(path, InvalidFormat)],
                BoundRecordDecl { Transitions: { } moves } when moves is not { WholeRecord: false, InitRecord: null, InitState: not null, TargetField: not null } =>
                    [new(path, "CreationNotAllowed")],
                BoundRecordDecl record => Fields(record.ProtectedFields(), path)
                    .Concat(record.Checks.Select((check, i) => surface.FieldsRead(module, record.Name, i) is { Count: 1 } reads
                        ? new Error(path.Add(Wire(reads.First())), check.Failure(null, record.Fields.First(field => field.Name == reads.First()).Type, allowInference: true).Code)
                        : new Error(path, check.Failure(null, null, allowInference: false).Code)))
                    .Concat(record.Transitions is { TargetField: { } state } ? [new(path.Add(Wire(state)), "InvalidInitialState")] : [])
                    .Prepend(new(path, InvalidFormat)),
                BoundErrorDecl error => Cases(error.AsUnion(module.EffectiveVariantsOf(error))),
                BoundUnionDecl union => Cases(union),
                _ => throw new InvalidOperationException($"{declaration.GetType().Name} has no parser"),
            };
            foreach (var error in errors) yield return error;
            _open.Remove(instance);

            IEnumerable<Error> Cases(BoundUnionDecl union)
            {
                if (union.Transitions is { InitState: null }) return [new(path, "CreationNotAllowed")];
                // Creation reads the payload of the initial state alone.
                var start = union.Transitions?.InitState;
                var typed = union.TypeCases.Length > 0;
                var payload = path.Add(new Step.Field("value"));
                var cases = union.TypeCases.Select(each => (Name: each.CaseName, Errors: Slot(At(each), payload, redact: false)))
                    .Concat(union.Variants.Select(variant => (variant.Name, Errors: variant.Fields.IsEmpty ? []
                        : typed ? Fields(variant.Fields, payload).Prepend(new(payload, InvalidFormat))
                        : Fields(variant.Fields, path.Add(new Step.Field(variant.Name)))))).ToList();
                return cases.Where(each => start is null || each.Name == start).SelectMany(each => each.Errors)
                    .Concat(start is not null && cases.Any(each => each.Name != start) ? [new(path, "InvalidInitialState")] : [])
                    .Prepend(new(path, "UnknownUnionTag")).Prepend(new(path, InvalidFormat));
            }
        }

        private bool IsOptionAlias(BoundType type) =>
            surface.Find(type) is { Declaration: BoundTypeAliasDecl { Base.Type: { } written } }
            && (IsBuiltIn(written, "Option") || IsOptionAlias(written));

        /// <summary>Whether a map key of this type is JSON text: a record or a union.</summary>
        private bool IsStructured(BoundType type) => surface.Find(type)?.Declaration switch
        {
            BoundTypeAliasDecl { Base.Type: { } written } => IsStructured(written),
            BoundShapeDecl or BoundUnionDecl or BoundErrorDecl => true,
            _ => false,
        };

        private static bool IsBuiltIn(BoundType type, string name) => type.Identity is BoundTypeIdentity.BuiltIn builtIn && builtIn.Name == name;
    }

    private (BoundModule Module, BoundDecl Declaration)? Find(BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared { ModuleName: var module, Name: var name } && _declarations.TryGetValue((module, name), out var found)
            ? found : null;

    /// <summary>Each code that <paramref name="type"/> can give at any depth, and whether one comes from a protected value.</summary>
    private (ImmutableHashSet<string> Codes, bool Redacts) Whole(BoundType type, BoundModule root)
    {
        var instance = ConversionLattice.Key(type);
        if (_whole.TryGetValue(instance, out var known)) return known;
        // The walk itself opens each type it meets again, so a type that is still being read adds nothing.
        _whole[instance] = ([], false);
        var walk = new Walk(this, root);
        var errors = walk.Of(type);
        return _whole[instance] = ([.. errors.Select(error => error.Code)], walk.Redacts);
    }
}
