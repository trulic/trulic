using System;

namespace Trulic.Runtime;

public record TrulicContext(DateTimeOffset Moment, Guid CauseId, TrulicSeed Seed);

public struct TrulicSeed
{
    private readonly long _state;

    public TrulicSeed(long state)
    {
        _state = state;
    }
    
    // Stub implementation for now
    public (TrulicSeed NextSeed, long Value) NextInteger()
    {
        // Simple LCG for stub
        long nextState = _state * 6364136223846793005 + 1;
        return (new TrulicSeed(nextState), nextState);
    }
}
