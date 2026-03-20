namespace RepoForge.Services;

public static class TopologicalSorter
{
    public static List<T> Sort<T>(IEnumerable<T> items, Func<T, IEnumerable<T>> getDependencies)
    {
        var sorted = new List<T>();
        var visited = new HashSet<T>();
        var visiting = new HashSet<T>();

        foreach (var item in items)
            Visit(item, getDependencies, sorted, visited, visiting);

        return sorted;
    }

    private static void Visit<T>(T item, Func<T, IEnumerable<T>> getDependencies,
        List<T> sorted, HashSet<T> visited, HashSet<T> visiting)
    {
        if (visited.Contains(item)) return;
        if (visiting.Contains(item))
            throw new InvalidOperationException("Circular dependency detected.");

        visiting.Add(item);
        foreach (var dep in getDependencies(item))
            Visit(dep, getDependencies, sorted, visited, visiting);
        visiting.Remove(item);
        visited.Add(item);
        sorted.Add(item);
    }
}
