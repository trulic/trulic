using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Trulic.Runtime.Internal;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicTree
{
    /// <summary>Visit a node once per occurrence. Its continuation consumes its children's results in declaration order.</summary>
    public static TResult Fold<TNode, TResult>(TNode root, Func<TNode, List<TNode>, Func<Queue<TResult>, TResult>> visit)
        where TNode : class
    {
        if (visit is null) throw new ArgumentNullException(nameof(visit));
        var active = new HashSet<object>(Identity.Instance);
        var work = new Stack<(TNode Node, Func<Queue<TResult>, TResult>? Finish, int Start)>();
        var children = new List<TNode>();
        var results = new List<TResult>();
        var inputs = new Queue<TResult>();
        work.Push((root, null, 0));
        while (work.Count > 0)
        {
            var (node, finish, start) = work.Pop();
            if (finish is null)
            {
                if (!active.Add(node)) throw new ArgumentException("A fold needs a finite tree.", nameof(root));
                children.Clear();
                work.Push((node, visit(node, children), results.Count));
                for (var index = children.Count - 1; index >= 0; index--)
                    work.Push((children[index], null, 0));
                continue;
            }

            active.Remove(node);
            for (var index = start; index < results.Count; index++) inputs.Enqueue(results[index]);
            results.RemoveRange(start, results.Count - start);
            results.Add(finish(inputs));
            if (inputs.Count != 0) throw new InvalidOperationException("The fold left a child result unread.");
        }
        return results[0];
    }

    /// <summary>Validate a tree in field order without one call frame per child.</summary>
    public static void Walk<TNode>(TNode root, Func<TNode, IEnumerable<TNode>> visit) where TNode : class
    {
        if (visit is null) throw new ArgumentNullException(nameof(visit));
        var active = new HashSet<object>(Identity.Instance);
        var work = new Stack<(TNode Node, IEnumerator<TNode> Children)>();
        void Enter(TNode node)
        {
            if (!active.Add(node)) throw new ArgumentException("Expected a finite tree.", nameof(root));
            work.Push((node, visit(node).GetEnumerator()));
        }
        try
        {
            Enter(root);
            while (work.Count > 0)
            {
                var (node, children) = work.Peek();
                if (children.MoveNext())
                    Enter(children.Current);
                else
                {
                    work.Pop();
                    active.Remove(node);
                    children.Dispose();
                }
            }
        }
        finally
        {
            while (work.Count > 0) work.Pop().Children.Dispose();
        }
    }

    // Structural equality here would walk the same tree recursively before the fold starts.
    private sealed class Identity : IEqualityComparer<object>
    {
        internal static readonly Identity Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
