using System;
using Trulic.Runtime;

var context = new TrulicContext(
    Moment: DateTimeOffset.UtcNow,
    CauseId: Guid.NewGuid(),
    Seed: new TrulicSeed(42)
);

var message = Demo.GetMessage(context);
Console.WriteLine(message);
