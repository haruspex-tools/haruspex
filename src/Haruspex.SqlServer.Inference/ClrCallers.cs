using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which names may reach a CLR scalar function's call, which the server may compute again after a filter tested it
/// (<see cref="ComputedAgain"/>): the CLR scalar functions themselves, and the T-SQL scalar functions, inline functions, views,
/// tables (by a computed column) and synonyms that name one, directly or through each other. A T-SQL scalar function calling one
/// is copied as the call is when it is inlined or schema-bound (observed: <c>A_filter_proves_nothing_of_a_t_sql_scalar_function_that_calls_a_marked_clr_function</c>).
/// </summary>
/// <remarks>
/// <para>
/// It is an over-approximation by name, as <see cref="MaskedReaders"/> is: a definition reaches one when it names, anywhere and in
/// any part of a name, a CLR scalar function or another definition that reaches one, found until nothing more is added. A name that
/// matches when the object is another only marks a value that wasn't, which claims less. Whether the server inlines a function
/// depends on rules haruspex doesn't model, so every T-SQL scalar function that reaches one is marked, inlined or not. A body the
/// source doesn't hold (an encrypted function's or view's) may call one, so it reaches one when the model has any.
/// </para>
/// <para>
/// A multi-statement table function's rows are stored before they are read, and a CLR table function's column was observed to
/// hold (<c>A_filter_holds_of_a_clr_table_functions_column_though_it_is_marked_deterministic</c>), so neither reaches one. A view
/// and an inline function read in a FROM clause need none of this, since their columns carry the mark from their own select lists
/// (<see cref="Value.ComputedAgain"/>); this is for a scalar function's call, whose body is not read as an expression, and for
/// a name read inside a subquery's text.
/// </para>
/// </remarks>
/// <param name="model">The model.</param>
internal sealed class ClrCallers(DatabaseModel model)
{
    private readonly Lazy<(Dictionary<ObjectName, string> Functions, Dictionary<string, string> Names)> found = new(() => Find(model));

    /// <summary>
    /// What a call of the scalar function <paramref name="function"/> reaches: its own name for a CLR function's, the CLR function
    /// a T-SQL one reaches (or why its body may), or null when it reaches none.
    /// </summary>
    public string? Of(ObjectName function) => found.Value.Functions.GetValueOrDefault(function);

    /// <summary>What a name written in a definition may reach, by its last part alone; null when it reaches none.</summary>
    public string? Named(string name) => found.Value.Names.GetValueOrDefault(name);

    /// <summary>Whether the model has a CLR scalar function at all, so that any name may reach one.</summary>
    public bool Any => found.Value.Functions.Count > 0;

    private static (Dictionary<ObjectName, string>, Dictionary<string, string>) Find(DatabaseModel model)
    {
        var functions = new Dictionary<ObjectName, string>();
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var function in model.Functions.OfType<ScalarFunction>().Where(f => f.Body is ClrBody))
        {
            functions[function.Name] = function.Name.ToString();
            named.TryAdd(function.Name.Name, function.Name.ToString());
        }

        if (functions.Count == 0)
            return (functions, named);

        var unread = $"{functions.Keys.First()} or another, as its body isn't in the source";
        var bodies = model.Functions.Where(f => f is ScalarFunction { Body: not ClrBody } or InlineFunction).Cast<SchemaObject>()
            .Concat(model.Views)
            .Concat(model.Tables)
            .Select(o => (Object: o, Names: NamesIn(o)))
            .ToList();
        var synonyms = model.Synonyms.Select(s => (s.Name, Target: s.For.Name)).ToList();

        var done = new HashSet<ObjectName>();
        bool changed;
        do
        {
            changed = false;
            foreach (var (definition, names) in bodies.Where(b => !done.Contains(b.Object.Name)))
            {
                var reaches = names is null ? unread : names.Select(n => named.GetValueOrDefault(n)).FirstOrDefault(r => r is not null);
                if (reaches is null)
                    continue;
                done.Add(definition.Name);
                if (definition is ScalarFunction)
                    functions[definition.Name] = reaches;
                named.TryAdd(definition.Name.Name, reaches);
                changed = true;
            }

            foreach (var (name, target) in synonyms.Where(s => !named.ContainsKey(s.Name.Name)))
            {
                if (named.GetValueOrDefault(target) is { } reaches)
                {
                    named[name.Name] = reaches;
                    changed = true;
                }
            }
        }
        while (changed);

        return (functions, named);
    }

    /// <summary>
    /// Every identifier in a definition: the names it may read; for a table, in its computed columns' expressions. Null for a body
    /// the source doesn't hold.
    /// </summary>
    private static HashSet<string>? NamesIn(SchemaObject definition)
    {
        var fragments = definition switch
        {
            ScalarFunction { Body: SqlBody body } => [body.Statements],
            ScalarFunction { Body: EncryptedBody } => [null],
            InlineFunction inline => [inline.Query],
            View view => [view.Query],
            Table table => [.. table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>()],
            _ => (List<TSqlFragment?>)[],
        };
        var identifiers = new Identifiers();
        foreach (var fragment in fragments)
        {
            if (fragment is null)
                return null;
            fragment.Accept(identifiers);
        }

        return identifiers.Found;
    }

    /// <summary>Collects the value of every identifier a walk of a tree meets.</summary>
    private sealed class Identifiers : TSqlFragmentVisitor
    {
        public HashSet<string> Found { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(Identifier node) => Found.Add(node.Value);
    }
}
