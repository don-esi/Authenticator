using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;

namespace Authenticator.Benchmarks;

/// <summary>
/// Algorithm proxy for ConsolidateWindow password reveal:
/// recursive full-tree walk (legacy) vs registered password-box set (current).
/// </summary>
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
public class PasswordRevealScanBenchmarks
{
    private Node _root = null!;
    private List<Node> _registeredPasswordBoxes = null!;

    [Params(500, 2000)]
    public int NodeCount { get; set; }

    [GlobalSetup]
    public void GlobalSetup()
    {
        // Fan-out tree: ~NodeCount nodes, ~10% tagged as password boxes, ~25% "in viewport".
        _root = new Node();
        _registeredPasswordBoxes = new List<Node>();
        var remaining = NodeCount - 1;
        var queue = new Queue<Node>();
        queue.Enqueue(_root);
        var id = 0;
        while (remaining > 0 && queue.Count > 0)
        {
            var parent = queue.Dequeue();
            var children = Math.Min(4, remaining);
            for (var i = 0; i < children; i++)
            {
                var child = new Node
                {
                    IsPasswordBox = id % 10 == 0,
                    InViewport = id % 4 == 0
                };
                parent.Children.Add(child);
                queue.Enqueue(child);
                if (child.IsPasswordBox)
                    _registeredPasswordBoxes.Add(child);
                id++;
                remaining--;
            }
        }
    }

    [Benchmark(Baseline = true, Description = "Recursive FindPasswordBoxes + viewport filter (legacy)")]
    public int FindPasswordBoxes_FullTreeThenFilter()
    {
        var count = 0;
        foreach (var box in FindPasswordBoxes(_root))
        {
            if (!box.InViewport)
                continue;
            count++;
        }

        return count;
    }

    [Benchmark(Description = "Registered password boxes + viewport filter")]
    public int FindPasswordBoxes_RegisteredThenFilter()
    {
        var count = 0;
        foreach (var box in _registeredPasswordBoxes)
        {
            if (!box.InViewport)
                continue;
            count++;
        }

        return count;
    }

    private static IEnumerable<Node> FindPasswordBoxes(Node root)
    {
        foreach (var child in root.Children)
        {
            if (child.IsPasswordBox)
                yield return child;
            foreach (var nested in FindPasswordBoxes(child))
                yield return nested;
        }
    }

    private sealed class Node
    {
        public bool IsPasswordBox { get; init; }
        public bool InViewport { get; init; }
        public List<Node> Children { get; } = new();
    }
}
