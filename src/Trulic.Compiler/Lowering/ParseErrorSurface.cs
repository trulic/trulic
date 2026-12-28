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
    private readonly Dictionary<(string Type, Source Source), (ImmutableArray<Error> Errors, ImmutableArray<Call> Calls)> _own = [];
    private readonly Dictionary<(string Type, Source Source), Reach> _reach = [];
    private readonly Dictionary<BoundModule, HashSet<string>> _redactingTags = [];
    private readonly IReadOnlyList<BoundModule> _modules;
    private readonly TrulicProjectConfig _config;

    public ParseErrorSurface(IReadOnlyList<BoundModule> modules, TrulicProjectConfig config)
    {
        _modules = modules;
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
            .Select(declaration => new ParseErrors(declaration.Name, Paths(OfRoot(module, declaration)))),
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

    /// <param name="IsCut">Whether a field with a redacting tag cut the path (<see cref="Cut"/>).</param>
    private sealed record Error(ImmutableArray<Step> Path, string Code, bool IsCut = false);

    /// <summary>The declaration whose parser reads a type, with what its type parameters stand for.</summary>
    private sealed record Reader(BoundModule Module, string Declaration, Dictionary<string, Read> Arguments);

    /// <summary>A type as <paramref name="In"/> writes it.</summary>
    private sealed record Read(BoundType Type, Reader In);

    /// <summary>One parser that calls another. <paramref name="Cuts"/>: the caller cuts each error it gets back.
    /// <paramref name="IsForeign"/>: another project has the parser, so the path starts again at its root.</summary>
    private sealed record Call(Read Type, Source Source, bool Cuts, bool IsForeign);

    /// <summary>What the parser of one type reaches: each type, the codes that keep their path, and the codes that a cut moves
    /// to a map above the type.</summary>
    private sealed record Reach(HashSet<string> Types, HashSet<string> Kept, HashSet<string> Cut);

    /// <summary>What a parser reads: a JSON value, or a map key as text or as the JSON that the text holds.</summary>
    private enum Source { Json, KeyText, KeyJson }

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

    private List<Error> OfRoot(BoundModule module, BoundDecl declaration)
    {
        var type = BoundType.Made(declaration.Name, new BoundTypeIdentity.Declared(module.Name, declaration.Name), [], declaration.Location);
        var errors = new Walk(this, calls: null).Declared(new Read(type, new Reader(module, declaration.Name, [])), [], Source.Json).ToList();
        if (declaration is BoundTypeAliasDecl && !IsOptionAlias(type) || declaration is BoundEnumDecl)
            errors.Add(new([], MissingRequired));
        return errors;
    }

    /// <summary>A field with a redacting tag cuts each path that another parser returns to it at the first map key.</summary>
    private static Error Cut(Error error) =>
        error.Path.Select((step, i) => (step, i)).FirstOrDefault(at => at.step is Step.Key) is { step: not null, i: var key }
            ? new(error.Path.RemoveRange(key, error.Path.Length - key), error.Code, IsCut: true) : error with { IsCut = true };

    /// <param name="calls">Collects the parsers that the type calls, in place of their errors. Null to follow them.</param>
    private sealed class Walk(ParseErrorSurface surface, List<Call>? calls)
    {
        private readonly HashSet<string> _open = new(StringComparer.Ordinal);

        /// <summary>A place that can also be absent or null.</summary>
        private IEnumerable<Error> Slot(Read? type, ImmutableArray<Step> path, bool redact) =>
            type is not null && Argument(type).Type is var read && (IsBuiltIn(read, "Option") || surface.IsOptionAlias(read))
                ? Value(type, path, redact)
                : Value(type, path, redact).Prepend(new(path, MissingRequired));

        /// <summary>A value that is present.</summary>
        private IEnumerable<Error> Value(Read? written, ImmutableArray<Step> path, bool redact, Source source = Source.Json)
        {
            if (written is null) return [new(path, InvalidFormat)];
            var read = Argument(written);
            if (surface.Find(read.Type) is not null) return Called(read, path, redact, source);
            var type = read.Type;
            Read At(int argument) => new(type.TypeArguments[argument], read.In);
            if (IsBuiltIn(type, "Option") && type.TypeArguments.Count == 1)
                return Value(At(0), path, redact, source);
            if (IsBuiltIn(type, "List") && type.TypeArguments.Count == 1)
                return Slot(At(0), path.Add(new Step.Index()), redact).Prepend(new(path, InvalidFormat));
            if (IsBuiltIn(type, "Map") && type.TypeArguments.Count == 2)
            {
                // An entry of a protected map reports at the map: its key is protected too.
                var entry = redact ? path : path.Add(new Step.Key());
                return Value(At(0), entry, redact, surface.IsStructured(At(0).Type) ? Source.KeyJson : Source.KeyText)
                    .Concat(Slot(At(1), entry, redact)).Prepend(new(path, InvalidFormat));
            }
            if (IsBuiltIn(type, "String") && source is Source.KeyText) return [];
            IEnumerable<Error> scalar = IsBuiltIn(type, "Instant") ? [new(path, InvalidFormat), new(path, "MissingTimeZone")] : [new(path, InvalidFormat)];
            // The parser of a type argument comes from outside the generic type, also for a scalar.
            return redact && !ReferenceEquals(read, written) ? scalar.Select(Cut) : scalar;
        }

        private IEnumerable<Error> Called(Read type, ImmutableArray<Step> path, bool redact, Source source)
        {
            var isForeign = surface.ProjectOf(surface.Find(type.Type)!.Value.Module) != surface.ProjectOf(type.In.Module);
            if (calls is not null)
            {
                calls.Add(new(type, source, redact, isForeign));
                return [];
            }
            var errors = isForeign
                ? Declared(type, [], source).Select(error => error with { Path = path.AddRange(error.Path) })
                : Declared(type, path, source);
            return redact ? errors.Select(Cut) : errors;
        }

        public IEnumerable<Error> Declared(Read type, ImmutableArray<Step> path, Source source)
        {
            var instance = surface.Key(type);
            if (calls is null)
            {
                // A type that leads back to one the walk is in would repeat its paths without end.
                var reach = surface.ReachOf(type, source);
                if (reach.Types.Overlaps(_open))
                    return reach.Kept.Select(code => new Error(path.Add(new Step.Below()), code))
                        .Concat(reach.Cut.Select(code => Cut(new Error(path.Add(new Step.Below()), code))));
            }
            _open.Add(instance);
            var (module, declaration) = surface.Find(type.Type)!.Value;
            var reader = new Reader(module, declaration.Name, ParametersOf(declaration).Take(type.Type.TypeArguments.Count)
                .Select((name, i) => (Name: name, Argument: Argument(new(type.Type.TypeArguments[i], type.In))))
                .GroupBy(each => each.Name, StringComparer.Ordinal).ToDictionary(each => each.Key, each => each.First().Argument, StringComparer.Ordinal));
            Read? At(BoundTypeRef written) => written.Type is { } bound ? new(bound, reader) : null;
            Step Wire(string field) => new Step.Field(surface._config.BoundaryFor(module.Name).WireName(field));
            bool IsProtected(BoundField field) => field.Tags.Any(tag => surface.RedactingTags(module).Contains(tag.Name));
            IEnumerable<Error> Fields(IEnumerable<BoundField> fields, ImmutableArray<Step> at) =>
                fields.SelectMany(field => Slot(At(field.Type), at.Add(Wire(field.Name)), IsProtected(field)));

            List<Error> errors = [.. declaration switch
            {
                BoundTypeAliasDecl alias => Value(At(alias.Base), path, redact: false, source)
                    .Concat(alias.Checks.Select(check => new Error(path, check.Failure(alias.Name, alias.Base, allowInference: true).Code)))
                    // A key can hold the JSON `null`. Any other place answers for null itself.
                    .Concat(source is Source.KeyJson ? [new(path, MissingRequired)] : []),
                BoundEnumDecl => source is Source.KeyText ? [new(path, "UnknownEnumValue")] : [new(path, "UnknownEnumValue"), new(path, InvalidFormat)],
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
            }];
            _open.Remove(instance);
            return errors;

            IEnumerable<Error> Cases(BoundUnionDecl union)
            {
                if (union.Transitions is { InitState: null }) return [new(path, "CreationNotAllowed")];
                // Creation reads the payload of the initial state alone.
                var start = union.Transitions?.InitState;
                bool IsRead(string name) => start is null || name == start;
                var typed = union.TypeCases.Length > 0;
                var payload = path.Add(new Step.Field("value"));
                var types = union.TypeCases.Where(each => IsRead(each.CaseName)).SelectMany(each => Slot(At(each), payload, redact: false));
                var variants = union.Variants.Where(each => IsRead(each.Name)).SelectMany(variant => variant.Fields.IsEmpty ? []
                    : typed ? Fields(variant.Fields, payload).Prepend(new(payload, InvalidFormat))
                    : Fields(variant.Fields, path.Add(new Step.Field(variant.Name))));
                return types.Concat(variants)
                    .Concat(union.TypeCases.Select(each => each.CaseName).Concat(union.Variants.Select(each => each.Name)).All(IsRead)
                        ? [] : [new(path, "InvalidInitialState")])
                    .Prepend(new(path, "UnknownUnionTag")).Prepend(new(path, InvalidFormat));
            }
        }
    }

    /// <summary>What a type parameter stands for, or the type itself.</summary>
    private static Read Argument(Read type) =>
        type.Type.Identity is BoundTypeIdentity.TypeParameter parameter && type.In.Arguments.TryGetValue(parameter.Name, out var argument)
            ? argument : type;

    /// <summary>The identity of the parser of the type: its declaration and each type argument, with the project that the
    /// argument comes from. Whether a call is foreign depends on that project.</summary>
    private string Key(Read written)
    {
        var read = Argument(written);
        var name = read.Type.Identity switch
        {
            BoundTypeIdentity.Declared declared => $"{declared.ModuleName}::{declared.Name}",
            BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
            _ => ConversionLattice.Key(read.Type),
        };
        return read.Type.TypeArguments.Count == 0 ? name
            : $"{name}<{string.Join(", ", read.Type.TypeArguments.Select(argument => Origin(new(argument, read.In))))}>";

        string Origin(Read argument) => $"{ProjectOf(Argument(argument).In.Module)}|{Key(argument)}";
    }

    /// <summary>The tags that redact where the project of <paramref name="module"/> emits its parsers
    /// (<see cref="CodeGen.CSharpEmitter.CollectRedactingTags"/>).</summary>
    private HashSet<string> RedactingTags(BoundModule module)
    {
        if (!_redactingTags.TryGetValue(module, out var tags))
            _redactingTags[module] = tags = CodeGen.CSharpEmitter.CollectRedactingTags(
                [.. _modules.Where(other => _config.Reads(module.Name, other.Name)).Select(other => other.Syntax)]);
        return tags;
    }

    private bool IsOptionAlias(BoundType type) =>
        Find(type) is { Declaration: BoundTypeAliasDecl { Base.Type: { } written } }
        && (IsBuiltIn(written, "Option") || IsOptionAlias(written));

    /// <summary>Whether a map key of this type is JSON text: a record or a union.</summary>
    private bool IsStructured(BoundType type) => Find(type)?.Declaration switch
    {
        BoundTypeAliasDecl { Base.Type: { } written } => IsStructured(written),
        BoundShapeDecl or BoundUnionDecl or BoundErrorDecl => true,
        _ => false,
    };

    private static bool IsBuiltIn(BoundType type, string name) => type.Identity is BoundTypeIdentity.BuiltIn builtIn && builtIn.Name == name;

    private string? ProjectOf(BoundModule module) => _config.ProjectOf(module.Name);

    private (BoundModule Module, BoundDecl Declaration)? Find(BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared { ModuleName: var module, Name: var name } && _declarations.TryGetValue((module, name), out var found)
            ? found : null;

    /// <summary>The errors that the parser of <paramref name="type"/> itself gives, and the parsers it calls.</summary>
    private (ImmutableArray<Error> Errors, ImmutableArray<Call> Calls) Own(Read type, Source source)
    {
        if (_own.TryGetValue((Key(type), source), out var known)) return known;
        var calls = new List<Call>();
        var errors = new Walk(this, calls).Declared(type, [], source).ToImmutableArray();
        return _own[(Key(type), source)] = (errors, [.. calls]);
    }

    private Reach ReachOf(Read type, Source source)
    {
        if (_reach.TryGetValue((Key(type), source), out var known)) return known;
        // A cut in another project cannot pass the root of the parser that the project has.
        var inProject = Reached(type, source, call => call is { Cuts: false, IsForeign: false }).Values;
        IEnumerable<string> Codes(bool cut) => inProject.SelectMany(each =>
            each.Errors.Where(error => error.IsCut == cut).Select(error => error.Code)
                .Concat(each.Calls.Where(call => cut ? call.Cuts : call is { Cuts: false, IsForeign: true })
                    .SelectMany(call => Reached(call.Type, call.Source, _ => true).Values.SelectMany(any => any.Errors.Select(error => error.Code)))));
        return _reach[(Key(type), source)] = new(
            [.. Reached(type, source, _ => true).Keys.Select(reached => reached.Type)], [.. Codes(cut: false)], [.. Codes(cut: true)]);
    }

    private Dictionary<(string Type, Source Source), (ImmutableArray<Error> Errors, ImmutableArray<Call> Calls)> Reached(
        Read type, Source source, Func<Call, bool> follows)
    {
        var reached = new Dictionary<(string Type, Source Source), (ImmutableArray<Error> Errors, ImmutableArray<Call> Calls)>();
        var pending = new Stack<(Read Type, Source Source)>([(type, source)]);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            var key = (Key(next.Type), next.Source);
            if (reached.ContainsKey(key)) continue;
            reached[key] = Own(next.Type, next.Source);
            foreach (var call in reached[key].Calls.Where(follows))
                pending.Push((call.Type, call.Source));
        }
        return reached;
    }
}
