using System.Collections.Generic;

namespace Trulic.Lsp.Verification;

public sealed record LiveDecorationsParams(
    string Uri,
    IReadOnlyList<LiveDecoration> Decorations);

public static class LiveDecorationsMethod
{
    public const string Name = "trulic/liveDecorations";
}

public interface ILiveDecorationPublisher
{
    void Publish(LiveDecorationsParams payload);
}
