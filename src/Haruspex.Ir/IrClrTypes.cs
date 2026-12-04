namespace Haruspex.Ir;

/// <summary>What the IR can say of two CLR types' definitions (0.48), each in its own document.</summary>
internal static class IrClrTypes
{
    /// <summary>
    /// Whether two CLR types are the same type: the same name, class and assembly, and every assembly their values come from, the
    /// type's own and each one it needs, defined alike in both documents.
    /// </summary>
    public static bool Same(IrDocument first, IrClrType a, IrDocument second, IrClrType b) =>
        string.Equals(a.Bracketed, b.Bracketed, StringComparison.OrdinalIgnoreCase) && SameImplementation(first, a, second, b);

    /// <summary>Whether two CLR types' values come from the same class in the same assemblies, whatever each type is named.</summary>
    public static bool SameImplementation(IrDocument first, IrClrType a, IrDocument second, IrClrType b) =>
        string.Equals(a.Class, b.Class, StringComparison.Ordinal) && SameAssemblies(first, a.Assembly, second, b.Assembly);

    /// <summary>
    /// Whether the assembly <paramref name="a"/> names in <paramref name="first"/>, with every one it needs, is defined as the one
    /// <paramref name="b"/> names in <paramref name="second"/>, with every one that needs: the same names, each defined alike.
    /// </summary>
    public static bool SameAssemblies(IrDocument first, string a, IrDocument second, string b)
    {
        if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || Closure(first, a) is not { } mine || Closure(second, b) is not { } theirs)
            return false;
        return mine.Count == theirs.Count
            && mine.All(m => theirs.TryGetValue(m.Key, out var other) && m.Value.Defines(other));
    }

    /// <summary>
    /// The assembly and every one it needs, by name without case; null when one isn't defined in the document, which a document the
    /// reader accepts never leaves.
    /// </summary>
    public static Dictionary<string, IrAssembly>? Closure(IrDocument document, string start)
    {
        var found = new Dictionary<string, IrAssembly>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>([start]);
        while (queue.TryDequeue(out var name))
        {
            if (found.ContainsKey(name))
                continue;
            if (!document.Assemblies.TryGetValue(name, out var assembly))
                return null;
            found.Add(name, assembly);
            foreach (var reference in assembly.References)
                queue.Enqueue(reference);
        }

        return found;
    }
}
