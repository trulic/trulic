using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static partial class LogicHasher
{
    /// <summary>The text a logic form is written in. Every value is self-delimiting, so two different forms never
    /// write the same text.</summary>
    private sealed class LogicText
    {
        private readonly StringBuilder _text;

        internal LogicText(StringBuilder text) => _text = text;

        internal StringBuilder Builder => _text;

        internal void Open(string kind) => _text.Append(kind).Append('{');

        internal void Close() => _text.Append('}');

        internal void Absent() => _text.Append('~');

        internal void Text(string? value)
        {
            if (value is null)
            {
                Absent();
                return;
            }
            _text.Append('\'').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }

        internal void Texts(IReadOnlyList<string>? values)
        {
            if (values is null)
            {
                Absent();
                return;
            }
            _text.Append('[');
            foreach (var value in values)
                Text(value);
            _text.Append(']');
        }

        internal void Texts(ImmutableArray<string> values)
        {
            _text.Append('[');
            foreach (var value in values)
                Text(value);
            _text.Append(']');
        }

        internal void Texts(ImmutableArray<string>? values)
        {
            if (values is { } present) Texts(present);
            else Absent();
        }

        internal void Flag(bool value) => _text.Append(value ? 'T' : 'F');

        internal void Number(long value) => _text.Append('#').Append(value.ToString(CultureInfo.InvariantCulture)).Append(';');

        internal void Number(long? value)
        {
            if (value is { } known) Number(known);
            else Absent();
        }

        internal void Type(BoundType? type)
        {
            if (type is null)
            {
                Absent();
                return;
            }
            _text.Append('(');
            switch (type.Identity)
            {
                case BoundTypeIdentity.BuiltIn builtIn:
                    _text.Append('b').Append(builtIn.Name);
                    break;
                case BoundTypeIdentity.Declared declared:
                    _text.Append('d').Append(declared.ModuleName).Append('.').Append(declared.Name);
                    break;
                case BoundTypeIdentity.TypeParameter parameter:
                    _text.Append('p').Append(parameter.ModuleName).Append('.').Append(parameter.DeclarationName)
                        .Append('\'').Append(parameter.Name);
                    break;
                case BoundTypeIdentity.Case narrowed:
                    _text.Append('c').Append(narrowed.ModuleName).Append('.').Append(narrowed.UnionName).Append('.')
                        .Append(narrowed.CaseName);
                    break;
                default:
                    throw new UnformedNodeException(type.Identity);
            }
            foreach (var argument in type.TypeArguments)
                Type(argument);
            _text.Append(')');
        }

        internal void Symbol(BoundSymbol? symbol)
        {
            switch (symbol)
            {
                case null:
                    Absent();
                    return;
                case BoundDeclarationSymbol declaration:
                    Open("decl");
                    Text(declaration.Module);
                    break;
                case BoundVariantSymbol variant:
                    Open("variant");
                    Type(variant.Owner);
                    break;
                case BoundExampleSymbol example:
                    Open("example");
                    Type(example.Owner);
                    break;
                case BoundMemberSymbol member:
                    Open("member");
                    Type(member.Owner);
                    Type(member.ExampleOwner);
                    break;
                case BoundTransitionSymbol transition:
                    Open("transition");
                    Type(transition.Owner);
                    break;
                case BoundParameterSymbol:
                    Open("param");
                    break;
                case BoundLocalSymbol:
                    Open("let");
                    break;
                case BoundLambdaParameterSymbol:
                    Open("lambda");
                    break;
                case BoundPatternBinderSymbol:
                    Open("binder");
                    break;
                case BoundForallBinderSymbol:
                    Open("forall");
                    break;
                case BoundFieldSymbol:
                    Open("field");
                    break;
                case BoundCapabilitySymbol:
                    Open("capability");
                    break;
                case BoundIntrinsicSymbol:
                    Open("builtin");
                    break;
                default:
                    throw new UnformedNodeException(symbol);
            }
            Text(symbol.Name);
            Close();
        }

        internal void Conversion(BoundConversionKind conversion)
        {
            switch (conversion)
            {
                case null:
                    throw new System.ArgumentNullException(nameof(conversion));
                case BoundConversionKind.Widen widen:
                    Open("widen");
                    Text(widen.From);
                    Text(widen.To);
                    break;
                case BoundConversionKind.ToBase toBase:
                    Open("base");
                    Number(toBase.Hops);
                    break;
                case BoundConversionKind.ToAlias toAlias:
                    Open("alias");
                    Number(toAlias.Hops);
                    break;
                case BoundConversionKind.ToTrait toTrait:
                    Open("trait");
                    Type(toTrait.Trait);
                    break;
                case BoundConversionKind.ToCase toCase:
                    Open("case");
                    Type(toCase.Union);
                    Text(toCase.Case);
                    break;
                case BoundConversionKind.Path path:
                    Open("path");
                    Conversion(path.First);
                    Conversion(path.Then);
                    break;
                case BoundConversionKind.Contents:
                    Open("contents");
                    break;
                default:
                    throw new UnformedNodeException(conversion);
            }
            Close();
        }
    }

    /// <summary>The failure of a logic form that meets a node kind it has no case for.</summary>
    internal sealed class UnformedNodeException(object node)
        : System.InvalidOperationException("The Logic Hash has no form for this node kind.")
    {
        internal object Node { get; } = node;
    }
}
