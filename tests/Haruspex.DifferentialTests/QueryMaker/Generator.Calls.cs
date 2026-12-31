using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The calls the generator writes: <c>EXEC</c> of a procedure of the schema, of a string and of <c>sp_executesql</c>, alone, with
/// <c>WITH RESULT SETS</c>, and written by <c>INSERT … EXEC</c> into a table variable or a temporary table that is then read.
/// </summary>
/// <remarks>
/// The columns declared for what a call returns are of the widest type of each family, so that the conversion to them fails for no
/// value. One declared <c>NOT NULL</c> fails when a NULL arrives (11553), so few are: numbers and dates.
/// </remarks>
internal sealed partial class Generator
{
    /// <summary>The share of statements that call.</summary>
    public const double CallShare = 0.14;

    // The seeds of the schema's own procedures, far from those of the generated ones and of the data.
    private const int CalleeSeeds = 300_000;

    /// <summary>The schema with one or two procedures for the generated ones to call, the same for the same seed.</summary>
    public static DatabaseSchema WithCallees(int seed, DatabaseSchema schema)
    {
        var count = 1 + (Mix(seed, CalleeSeeds) & 1);
        return schema with
        {
            Callees = [.. Enumerable.Range(1, count).Select(i =>
                new Build(new Random(Mix(seed, CalleeSeeds + i)), schema).Callee($"qm.callee{i.ToString(CultureInfo.InvariantCulture)}"))],
        };
    }

    private sealed partial class Build
    {
        /// <summary>
        /// A procedure to call: one query, or one of two of the same families by a condition, so that what a caller is told of a
        /// column is true of both.
        /// </summary>
        public Callee Callee(string name)
        {
            Parameterise(Next(2));
            var json = Roll() < 0.15;
            var (first, columns) = Read(null, json);
            if (json)
                return new Callee(Made(name, first), first.ToString().Contains(" FOR JSON ", StringComparison.Ordinal) ? [] : columns);
            if (Roll() >= 0.4)
                return new Callee(Made(name, first), columns);

            var (second, _) = Read([.. columns.Select(c => c.Family)], json: false);
            return new Callee(Made(name, Node.Of(Role.Statement, null, "IF ", Condition(), "\nBEGIN\n", first, "\nEND\nELSE\nBEGIN\n", second, "\nEND;")), columns);
        }

        private GeneratedProcedure Made(string name, Node statement) => new(name, [.. parameters], Node.List("", "\n", "", [statement]), []);

        /// <summary>A statement that runs something else: a procedure of the schema or a string.</summary>
        private Node Call()
        {
            ctes.Clear();
            var (call, columns) = Roll() < 0.55 ? CallProcedure() : Roll() < 0.5 ? CallString() : CallExecuteSql();
            var roll = Roll();

            // A string alone is one haruspex can't read, so it is mostly written where its columns are declared.
            if (columns.Count == 0 || roll < (call.Descendants().Any(n => n.Role == Role.Quoted) ? 0.1 : 0.35))
            {
                Use("call:alone");
                return Node.Of(Role.Statement, null, call, ";");
            }

            if (roll < 0.6)
            {
                Use("call:result-sets");
                var declared = columns.Select((c, i) => Node.Text(
                    $"c{(i + 1).ToString(CultureInfo.InvariantCulture)} {Widest(c.Family)}{(MayBeNotNull(c.Family) && Roll() < 0.2 ? " NOT NULL" : " NULL")}"));
                return Node.Of(Role.Statement, null, call, Node.Optional(Node.List(" WITH RESULT SETS ((", ", ", "))", declared)), ";");
            }

            return CallInto(call, columns);
        }

        /// <summary><c>INSERT … EXEC</c> into a table of its own, and a query of that table.</summary>
        private Node CallInto(Node call, IReadOnlyList<(string Name, Family Family)> columns)
        {
            var temporary = Roll() < 0.4;
            Use(temporary ? "call:into-temporary-table" : "call:into-table-variable");
            // A name of its own, since a procedure may declare several.
            var table = Alias(temporary ? "#t" : "@t");
            var names = columns.Select((_, i) => $"c{(i + 1).ToString(CultureInfo.InvariantCulture)}").ToList();
            var definitions = string.Join(", ", columns.Select((c, i) => $"{names[i]} {Widest(c.Family)} NULL"));
            var alias = Alias("r");
            ctes.Clear();
            var query = Select(Root(), null, 0, ordered: true, setOperand: false,
                first: (Node.Of(Role.Source, null, $"{table} AS {alias}"), [.. columns.Select((c, i) => new Scoped(alias, names[i], c.Family))]));
            return Node.Of(Role.Statement, null,
                $"{(temporary ? $"CREATE TABLE {table}" : $"DECLARE {table} TABLE")} ({definitions});\nINSERT INTO {table} ({string.Join(", ", names)}) ", call, ";\n", query.Node, ";");
        }

        private (Node Call, IReadOnlyList<(string Name, Family Family)> Columns) CallProcedure()
        {
            Use("call:procedure");
            var callee = Pick(schema.Callees);
            var arguments = callee.Procedure.Parameters.Select(p => Node.Text($"{p.Name} = {ArgumentOf(p)}")).ToList();
            return (Node.Of(Role.Fixed, null, $"EXEC {callee.Name}", arguments.Count > 0 ? Node.List(" ", ", ", "", arguments) : Node.Empty), callee.Columns);
        }

        /// <summary>What a call gives a parameter: a parameter of the caller's of the same type, or a constant, since an argument can't be an expression.</summary>
        private string ArgumentOf(Parameter parameter)
        {
            var given = parameters.Where(p => p.Type == parameter.Type).ToList();
            return given.Count > 0 && Roll() < 0.6 ? Pick(given).Name : Roll() < 0.2 ? "NULL" : Pick(Constants[parameter.Family]);
        }

        // No conversion of one to its parameter's type can fail.
        private static readonly Dictionary<Family, string[]> Constants = new()
        {
            [Family.Int] = ["0", "1", "7", "-3"],
            [Family.Decimal] = ["0", "1.5", "-99999.9999"],
            [Family.Float] = ["0e0", "-1.5e0"],
            [Family.Bit] = ["0", "1"],
            [Family.String] = ["N''", "N'a'", "'north'"],
            [Family.Date] = ["'0001-01-01'", "'2024-02-29'"],
            [Family.DateTime2] = ["'2024-06-01T12:30:00.123'"],
            [Family.Guid] = ["'00000000-0000-0000-0000-000000000000'"],
            [Family.Json] = ["N'{\"a\":1}'", "N'[]'"],
        };

        /// <summary><c>EXEC (N'…')</c>, whose text reads none of the procedure's parameters: they aren't in its scope.</summary>
        private (Node Call, IReadOnlyList<(string Name, Family Family)> Columns) CallString()
        {
            Use("call:string");
            var outside = parameters.ToList();
            parameters.Clear();
            var (text, columns) = ReadInString();
            parameters.AddRange(outside);
            return (Node.Of(Role.Fixed, null, "EXEC (", text, ")"), columns);
        }

        /// <summary><c>sp_executesql</c>, given each of the procedure's parameters under its own name.</summary>
        private (Node Call, IReadOnlyList<(string Name, Family Family)> Columns) CallExecuteSql()
        {
            Use("call:sp-executesql");
            var (text, columns) = ReadInString();
            var given = parameters.Count == 0 ? ""
                : $", N'{string.Join(", ", parameters.Select(p => $"{p.Name} {p.Type}"))}', {string.Join(", ", parameters.Select(p => $"{p.Name} = {p.Name}"))}";
            return (Node.Of(Role.Fixed, null, "EXEC sp_executesql ", text, given), columns);
        }

        private (Node Text, IReadOnlyList<(string Name, Family Family)> Columns) ReadInString()
        {
            var (statement, columns) = Read(null, json: false);
            return (Node.Quoted(statement), columns);
        }

        private static bool MayBeNotNull(Family family) => family.IsNumeric() || family is Family.Date or Family.DateTime2 or Family.DateTimeOffset;

        /// <summary>A type every value of the family converts to.</summary>
        private static string Widest(Family family) => family switch
        {
            Family.Int => "bigint",
            Family.Decimal => "decimal(38, 10)",
            Family.String => "nvarchar(max)",
            Family.DateTime2 => "datetime2(7)",
            Family.DateTimeOffset => "datetimeoffset(7)",
            Family.Time => "time(7)",
            Family.Binary => "varbinary(max)",
            // Text converts to it by itself, and it to text only when asked (257, 11538).
            Family.Json => "json",
            _ => family.NullType(),
        };
    }
}
