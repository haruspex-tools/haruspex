using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which functions may read a masked column, directly or through the views, functions and synonyms they name: a call of a scalar
/// one returns its mask to a caller without <c>UNMASK</c>, whatever its body does with the value (observed:
/// <c>A_scalar_function_that_reads_a_masked_column_returns_its_mask</c>).
/// </summary>
/// <remarks>
/// <para>
/// It is an over-approximation, by name: a body may read a masked column when it names, anywhere and in any part of a name, a
/// table with a masked column (of this database or another the source holds) or a view, function or synonym that may read one,
/// found until nothing more is added. Binding each body to say exactly which columns it reads would be more precise, but a name
/// that matches when the object is another only masks a result that wasn't, which claims less. A body reads no mask only where every object it
/// reads is proven to be here, or in another database a table with no masked column (<see cref="DefinitionReads"/>); one the source doesn't hold
/// (an encrypted module's) may read any table. A table with a column computed by a reader is one too. A CLR function reads through a
/// connection of its own, and returns a value its code computes, which is never masked as a whole.
/// </para>
/// <para>
/// A view and an inline function need none of this: their columns are read through their query, whose values carry their masks
/// (<see cref="Value.MaskedBy"/>). Only a scalar function's call, whose body is not read as an expression, is masked by this, and
/// any of them where an argument is read for its mask alone, which enters no body (<c>Typer.UnreadMask</c>).
/// </para>
/// </remarks>
/// <param name="model">The model.</param>
internal sealed class MaskedReaders(DatabaseModel model)
{
    private readonly Lazy<Dictionary<ObjectName, string>> readers = new(() => Find(model));

    /// <summary>A masked column <paramref name="function"/> may read, as a message names it; null when it reads none.</summary>
    public string? Of(Function function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return readers.Value.GetValueOrDefault(function.Name);
    }

    /// <summary>A masked column <paramref name="view"/> may read, as <see cref="Of(Function)"/> gives a function's.</summary>
    public string? Of(View view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return readers.Value.GetValueOrDefault(view.Name);
    }

    /// <summary>Whether any table the source holds, of this database or another, has a masked column.</summary>
    public bool Any { get; } = model.Tables.Concat(model.Databases.Values.SelectMany(d => d.Tables)).Any(t => t.Columns.Any(c => c.IsMasked));

    private static Dictionary<ObjectName, string> Find(DatabaseModel model)
    {
        // The masked column each name may stand for: a table's own, by its name alone, as a body may write it.
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in model.Tables.Concat(model.Databases.Values.SelectMany(d => d.Tables)))
        {
            if (table.Columns.FirstOrDefault(c => c.IsMasked) is { } column)
                named.TryAdd(table.Name.Name, $"the masked column {table.Name}.{column.Name}");
        }

        var readers = new Dictionary<ObjectName, string>();
        if (named.Count == 0)
            return readers;
        var anyMask = named.Values.First();
        foreach (var synonym in model.Synonyms.Where(s => DefinitionReads.Unproven(s, model)))
            named.TryAdd(synonym.Name.Name, Typer.Taken($"{synonym.For}, which isn't found"));

        // A table reads what its computed columns' expressions do: the server masks a column computed by a function that reads a masked one.
        var bodies = model.Functions.Select(f => (Named: (SchemaObject)f, Definition: DefinitionOf(f)))
            .Concat(model.Views.Select(v => (Named: (SchemaObject)v, Definition: DefinitionOf(v))))
            .Concat(model.Tables.Select(t => (Named: (SchemaObject)t, Definition: (IReadOnlyList<TSqlFragment>?)[.. t.Columns.Select(c => c.ComputedExpression).OfType<ScalarExpression>()])))
            .Where(b => b.Definition is not { Count: 0 })
            .Select(b => (b.Named, Reads: Reads(b.Named, b.Definition, model)))
            .ToList();
        var synonyms = model.Synonyms.Select(s => (s.Name, Target: s.For.Name)).ToList();

        bool changed;
        do
        {
            changed = false;
            foreach (var (module, reads) in bodies.Where(b => !readers.ContainsKey(b.Named.Name)))
            {
                var by = reads is not var (names, unproven) ? anyMask : names.Select(n => named.GetValueOrDefault(n)).FirstOrDefault(c => c is not null)
                    ?? (unproven is null ? null : Typer.Taken($"{unproven}, which isn't found"));
                if (by is null)
                    continue;
                readers[module.Name] = by;
                named.TryAdd(module.Name.Name, by);
                changed = true;
            }

            foreach (var (name, target) in synonyms.Where(s => !named.ContainsKey(s.Name.Name)))
            {
                if (named.GetValueOrDefault(target) is { } by)
                {
                    named[name.Name] = by;
                    changed = true;
                }
            }
        }
        while (changed);

        return readers;
    }

    /// <summary>
    /// The names a definition may read, every identifier in it and every object they surely mean, and the first thing it reads that isn't proven to be here
    /// (<see cref="DefinitionReads"/>); null where the definition isn't known.
    /// </summary>
    private static (HashSet<string> Names, string? Unproven)? Reads(SchemaObject named, IReadOnlyList<TSqlFragment>? definition, DatabaseModel model)
    {
        if (definition is null)
            return null;
        var identifiers = new Identifiers();
        string? unproven = null;
        foreach (var fragment in definition)
        {
            fragment.Accept(identifiers);
            var (found, unread) = DefinitionReads.Of(fragment, model, named.Name.Schema);
            identifiers.Found.UnionWith(found.Select(n => n.Name));
            unproven ??= unread;
        }

        return (identifiers.Found, unproven);
    }

    /// <summary>
    /// What a module runs; null where the source doesn't say, which may read anything: an encrypted one, a view without its query, or one with a second
    /// definition. None for a CLR body, whose value is never masked as a whole, or for one that runs nothing.
    /// </summary>
    private static IReadOnlyList<TSqlFragment>? DefinitionOf(Module module) => module switch
    {
        Function { Redefinition: not null } or View { Redefinition: not null } or View { Query: null } => null,
        ScalarFunction { Body: SqlBody body } => [body.Statements],
        TableFunction { Body: SqlBody body } => [body.Statements],
        ScalarFunction { Body: ClrBody or NoBody } or TableFunction { Body: ClrBody or NoBody } => [],
        InlineFunction inline => [inline.Query],
        View { Query: { } query } => [query],
        _ => null,
    };

    /// <summary>Collects the value of every identifier a walk of a tree meets.</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        public HashSet<string> Found { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(Identifier node) => Found.Add(node.Value);
    }
}
