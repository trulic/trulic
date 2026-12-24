using System;
using System.Collections.Generic;

namespace Trulic.Compiler.Analysis;

internal static class ReadCycles
{
    /// <summary>The shortest path from <paramref name="start"/> back to itself, both ends included, over what each node
    /// reads; null when it does not read itself.</summary>
    internal static List<T>? Through<T>(T start, Func<T, IEnumerable<T>> reads) where T : struct, IEquatable<T>
    {
        var previous = new Dictionary<T, T>();
        var queue = new Queue<T>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in reads(current))
            {
                if (next.Equals(start))
                {
                    var path = new List<T> { start };
                    for (var at = current; !at.Equals(start); at = previous[at])
                        path.Add(at);
                    path.Add(start);
                    path.Reverse();
                    return path;
                }
                if (previous.ContainsKey(next))
                    continue;
                previous[next] = current;
                queue.Enqueue(next);
            }
        }
        return null;
    }
}
