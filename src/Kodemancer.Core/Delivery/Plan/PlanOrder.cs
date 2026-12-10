namespace Kodemancer.Core.Delivery.Plan;

/// <summary>Execution order of a plan (DLV-010) and its dependency errors (DLV-011). Pure.</summary>
public static class PlanOrder
{
    /// <summary>
    /// DLV-010 natural id order: the non-digit prefix first (ordinal), then the trailing number compared as a number,
    /// so <c>T9</c> comes before <c>T10</c>; equal numbers fall back to the full id (<c>T01</c> vs <c>T1</c>).
    /// </summary>
    public static int CompareIds(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var (pa, na) = Split(a);
        var (pb, nb) = Split(b);
        var c = string.CompareOrdinal(pa, pb);
        if (c != 0)
            return c;
        if (na.Length > 0 && nb.Length > 0)
        {
            var (ta, tb) = (na.TrimStart('0'), nb.TrimStart('0'));
            c = ta.Length != tb.Length ? ta.Length.CompareTo(tb.Length) : string.CompareOrdinal(ta, tb);
            if (c != 0)
                return c;
        }
        else if (na.Length != nb.Length)
        {
            return na.Length == 0 ? -1 : 1;
        }
        return string.CompareOrdinal(a, b);
    }

    /// <summary>
    /// Topological order with natural-id ties (DLV-010). A dependency on an unknown task is <c>dependency_missing</c>; a
    /// cycle is <c>dependency_cycle</c> naming its members only, never the tasks that merely depend on it (DLV-011). With
    /// any error the order is empty: a plan with a broken graph has no order.
    /// </summary>
    public static (IReadOnlyList<string> Order, IReadOnlyList<PlanIssue> Errors) Compute(IReadOnlyList<TaskDocument> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var ids = tasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var errors = new List<PlanIssue>();
        foreach (var task in tasks)
        {
            foreach (var dep in task.DependsOn.Where(d => !ids.Contains(d)).Distinct(StringComparer.Ordinal))
                errors.Add(new(PlanCodes.DependencyMissing, $"{task.Id} depends on unknown task {dep} (DLV-011)", task.Id));
        }
        var deps = tasks.ToDictionary(t => t.Id, t => t.DependsOn.Where(ids.Contains).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        foreach (var cycle in Cycles(deps))
            errors.Add(new(PlanCodes.DependencyCycle, $"dependency cycle: {string.Join(", ", cycle)} (DLV-011)", cycle[0]));
        if (errors.Count > 0)
            return ([], errors);

        var order = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        var pending = ids.Order(Comparer<string>.Create(CompareIds)).ToList();
        while (pending.Count > 0)
        {
            var next = pending.First(id => deps[id].All(done.Contains)); // Acyclic: one is always ready.
            pending.Remove(next);
            done.Add(next);
            order.Add(next);
        }
        return (order, []);
    }

    /// <summary>Strongly connected components with more than one member, or a task depending on itself (Tarjan).</summary>
    private static List<List<string>> Cycles(Dictionary<string, List<string>> deps)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<List<string>>();
        var comparer = Comparer<string>.Create(CompareIds);

        void Visit(string v)
        {
            index[v] = low[v] = index.Count;
            stack.Push(v);
            onStack.Add(v);
            foreach (var w in deps[v])
            {
                if (!index.TryGetValue(w, out var wIndex))
                {
                    Visit(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack.Contains(w))
                {
                    low[v] = Math.Min(low[v], wIndex);
                }
            }
            if (low[v] != index[v])
                return;
            var scc = new List<string>();
            string x;
            do
            {
                x = stack.Pop();
                onStack.Remove(x);
                scc.Add(x);
            } while (x != v);
            if (scc.Count > 1 || deps[v].Contains(v, StringComparer.Ordinal))
                result.Add(scc.Order(comparer).ToList());
        }

        foreach (var id in deps.Keys.Order(comparer))
        {
            if (!index.ContainsKey(id))
                Visit(id);
        }
        return result.OrderBy(c => c[0], comparer).ToList();
    }

    private static (string Prefix, string Number) Split(string id)
    {
        var i = id.Length;
        while (i > 0 && char.IsAsciiDigit(id[i - 1]))
            i--;
        return (id[..i], id[i..]);
    }
}
