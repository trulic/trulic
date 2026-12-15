using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal enum RowSlotKind
{
    Parameter,

    Receiver,

    Capability,
}

internal sealed record RowSlot(
    SyntaxView Input,
    WrittenType? Declared,
    BoundType? Type,
    string Name,
    RowSlotKind Kind)
{
    public string SourceIn(string ownerPhrase) => SourceIn(Kind, Name, ownerPhrase);

    public static string SourceIn(RowSlotKind kind, string name, string ownerPhrase) => kind switch
    {
        RowSlotKind.Capability => $"capability '{name}' of {ownerPhrase}",
        RowSlotKind.Receiver => $"the receiver of {ownerPhrase}",
        _ => $"parameter '{name}' of {ownerPhrase}",
    };
}
