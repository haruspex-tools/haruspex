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
/// that matches when the object is another only masks a result that wasn't, which claims less. A body the source doesn't hold (an
/// encrypted function's) may read any table, so it may read a masked one when the model has any, and so may one that names a table or a
/// function the source doesn't have. A CLR function reads through a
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
        foreach (var synonym in model.Synonyms.Where(s => IsMissing(s, model)))
            named.TryAdd(synonym.Name.Name, Typer.Taken($"{synonym.For}, which isn't found"));

        var bodies = model.Functions.Select(f => (Module)f).Concat(model.Views)
            .Select(m => (Module: m, Names: m is Function { } f && IsEncrypted(f) ? null : NamesIn(m), Missing: MissingIn(m, model)))
            .ToList();
        var synonyms = model.Synonyms.Select(s => (s.Name, Target: s.For.Name)).ToList();

        bool changed;
        do
        {
            changed = false;
            foreach (var (module, names, missing) in bodies.Where(b => !readers.ContainsKey(b.Module.Name)))
            {
                var by = names is null ? anyMask : names.Select(n => named.GetValueOrDefault(n)).FirstOrDefault(c => c is not null)
                    ?? (missing is null ? null : Typer.Taken($"{missing}, which isn't found"));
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

    /// <summary>The first table or function a module's definition names that the source doesn't have, but for the system's own views; null when there is none.</summary>
    private static string? MissingIn(Module module, DatabaseModel model) =>
        DefinitionOf(module) is not { } definition ? null
        : StatementNames.InBindingOrder(definition, model, module.Name.Schema).FirstOrDefault(n => n.Kind switch
        {
            // A method of a column is written as a function of a schema is: spec.value(…).
            WrittenObjectKind.Missing => !(n.Written.Split('.') is [var schema, var name] && (SystemViews.IsSystemSchema(schema) || (XmlMethods.Named(name) is not null && !HasSchema(model, schema)))),
            WrittenObjectKind.Elsewhere => !model.Databases.ContainsKey(n.Written.Split('.')[0]),
            _ => false,
        })?.Written;

    /// <summary>Whether a synonym stands for something the source doesn't have, of this database or another.</summary>
    private static bool IsMissing(Synonym synonym, DatabaseModel model)
    {
        var target = synonym.For;
        if (target.Server is not null)
            return true;
        if (target.Database is { } database)
        {
            if (!model.Databases.TryGetValue(database, out var other))
                return true;
            model = other;
        }

        return !(target.Schema is { } schema ? [schema] : new[] { synonym.Name.Schema, "dbo" })
            .Select(s => new ObjectName(s, target.Name))
            .Any(n => model.FindTable(n) is not null || model.FindReadable(n) is not null || model.FindFunction(n) is not null || model.FindProcedure(n) is not null);
    }

    private static bool HasSchema(DatabaseModel model, string schema) =>
        model.Functions.Any(f => f.Name.Schema.Equals(schema, StringComparison.OrdinalIgnoreCase)) || model.Tables.Any(t => t.Name.Schema.Equals(schema, StringComparison.OrdinalIgnoreCase));

    private static bool IsEncrypted(Function function) => function switch
    {
        ScalarFunction { Body: EncryptedBody } or TableFunction { Body: EncryptedBody } => true,
        _ => false,
    };

    /// <summary>Every identifier in a module's definition: the names it may read; none for a CLR body or a view without its query.</summary>
    private static HashSet<string> NamesIn(Module module)
    {
        var identifiers = new Identifiers();
        DefinitionOf(module)?.Accept(identifiers);
        return identifiers.Found;
    }

    private static TSqlFragment? DefinitionOf(Module module) => module switch
    {
        ScalarFunction { Body: SqlBody body } => body.Statements,
        TableFunction { Body: SqlBody body } => body.Statements,
        InlineFunction inline => inline.Query,
        View view => view.Query,
        _ => null,
    };

    /// <summary>Collects the value of every identifier a walk of a tree meets.</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        public HashSet<string> Found { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(Identifier node) => Found.Add(node.Value);
    }
}
