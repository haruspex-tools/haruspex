using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The writes the generator writes: <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c> and <c>MERGE</c> over the schema's tables,
/// directly, through a join or <c>APPLY</c>, a CTE or a derived table, with <c>TOP</c>, and nearly always with an
/// <c>OUTPUT</c> the batch validates as any other result set. Each call of a procedure that writes runs in a transaction rolled
/// back after it (<see cref="Batch"/>), so every call sees the data set as loaded.
/// </summary>
/// <remarks>
/// What the server refuses is avoided by construction: a write through a CTE, a derived table or a join sets columns of one
/// table only (4405), through a plain query of columns (4403, 4406); a computed column or an identity is never written (271,
/// 8102); keys are made fresh, above every data set's (2627), and a reading's from an instrument that exists (547); a value
/// for a column with a CHECK is one the CHECK accepts; and a MERGE's source has one row for each key (8672). What a value
/// can still break (an overflow, a NULL in a NOT NULL column) is a run error the batch counts by form.
/// </remarks>
internal sealed partial class Generator
{
    /// <summary>The share of statements that write.</summary>
    public const double WriteShare = 0.25;

    private sealed partial class Build
    {
        // An instant no data set's reading has: a row a write inserts never repeats the key (instrument_id, taken_at).
        private const string FreshInstant = "CAST('2031-07-07T07:07:07.07+00:00' AS datetimeoffset(2))";

        // Keys above every data set's: an inserted row never repeats one.
        private const int FreshKey = 1_000_000;

        private const string RowNumber = "ROW_NUMBER() OVER (ORDER BY (SELECT NULL))";

        // Values each written column's constraints accept: its CHECK, its type's range, its NOT NULL.
        private static readonly Dictionary<string, string[]> Safe = new(StringComparer.Ordinal)
        {
            ["name"] = ["N'renamed'", "N''", "N'" + new string('x', 40) + "'"],
            ["region"] = ["'north'", "'south'", "'east'", "'west'"],
            ["elevation_m"] = ["CAST(-400 AS smallint)", "CAST(8800 AS smallint)", "CAST(0 AS smallint)"],
            ["opened"] = ["CAST('2024-02-29' AS date)", "CAST('0001-01-01' AS date)"],
            ["active"] = ["CAST(0 AS bit)", "CAST(1 AS bit)"],
            ["kind"] = ["CAST(1 AS tinyint)", "CAST(5 AS tinyint)"],
            ["serial"] = ["'S-1'", "''", "'" + new string('y', 20) + "'"],
            ["calibrated_at"] = ["CAST('0001-01-01T00:00:00' AS datetime2(3))", "CAST('2024-06-01T12:30:00.123' AS datetime2(3))"],
            ["tolerance"] = ["CAST(0 AS decimal(9, 4))", "99999.9999"],
            ["tag"] = ["CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier)", "CAST('FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF' AS uniqueidentifier)"],
            ["fingerprint"] = ["0x", "0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF"],
            ["value"] = ["0e0", "1.79E+308"],
            ["quality"] = ["CAST(1.5 AS real)", "CAST(-3.4E+38 AS real)"],
            ["cost"] = ["$1.25", "CAST(-922337203685477.5808 AS money)"],
            ["flag"] = ["'A'", "'X'"],
            ["batch"] = ["CAST(32767 AS smallint)", "CAST(0 AS smallint)"],
            ["note"] = ["N''", "N'crème café'"],
            ["memo_id"] = ["0", "2147483647"],
            ["body"] = ["''", "'memo'"],
            ["at"] = ["CAST('23:59:59' AS time(0))", "CAST('00:00:00' AS time(0))"],
            ["weight"] = ["0.0000000001", "-9999999999999999999999999999.9999999999"],
            ["ord"] = ["CAST(9223372036854775807 AS bigint)", "CAST(0 AS bigint)"],
            ["doc"] = ["N'{}'", "N'[1,2]'", "N'{\"a\":null}'"],
            ["spec"] = ["CAST(N'{\"a\":1}' AS json)", "CAST(N'[]' AS json)"],
        };

        // Columns any expression of their family may fill: no CHECK, no key and no foreign key holds them.
        private static readonly HashSet<string> Free =
            ["name", "serial", "note", "body", "fingerprint", "opened", "calibrated_at", "at", "active", "tag", "value", "cost"];

        private Node Write() => Roll() switch
        {
            < 0.17 => InsertValues(),
            < 0.3 => InsertSelect(),
            < 0.43 => Update(),
            < 0.56 => UpdateThrough(),
            < 0.72 => ThroughApply(),
            < 0.86 => Delete(),
            _ => Merge(),
        };

        // ---- INSERT -------------------------------------------------------------------------------

        private Node InsertValues()
        {
            // A reading needs an instrument that exists, which only INSERT … SELECT finds.
            var table = Pick([Schema.Station, Schema.Instrument, Schema.Memo]);
            Use("write:insert-values");
            var columns = Inserted(table);
            var rows = Enumerable.Range(1, 1 + Next(3))
                .Select(k => Node.List("(", ", ", ")", columns.Select(c => InsertedValue(table, c, k))));
            var output = Output(Pseudo("inserted", table), [], [], merge: false);
            return Node.Of(Role.Statement, null, $"INSERT INTO {table.Name} ({string.Join(", ", columns.Select(c => c.Name))})", output,
                Node.List("\nVALUES ", ", ", "", rows), ";");
        }

        private Node InsertSelect()
        {
            var table = Pick(Schema.Tables);
            Use("write:insert-select");
            (Node, IReadOnlyList<Scoped>)? first = null;
            string? instrument = null;
            if (table == Schema.Reading)
            {
                instrument = Alias("t");
                first = (Node.Of(Role.Source, null, $"qm.instrument AS {instrument}"), TableScope(Schema.Instrument, instrument));
            }

            var budget = 1 + Next(2);
            var (source, scoped) = Source(null, 0, ref budget, first);
            var context = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 0);
            var columns = Inserted(table);
            var values = columns.Select(c => SelectedValue(table, c, scoped, instrument, context));

            // A reading's instrument is never null, which an outer join could make it.
            var where = instrument is not null ? Node.Optional($"\nWHERE {instrument}.instrument_id IS NOT NULL")
                : Roll() < 0.4 ? Node.Optional("\nWHERE ", Predicate(context, 0)) : Node.Empty;
            var top = WriteTop();
            var output = Output(Pseudo("inserted", table), [], [], merge: false);
            return Node.Of(Role.Statement, null, "INSERT ", top, $"INTO {table.Name} ({string.Join(", ", columns.Select(c => c.Name))})", output,
                Node.List("\nSELECT ", ", ", "", values), "\nFROM ", source, where, ";");
        }

        /// <summary>The columns an INSERT writes: every one that must have a value, and some that may.</summary>
        private List<Column> Inserted(Table table) =>
            [.. table.Columns.Where(c => c.Inserted && (!c.Nullable || IsKeyOrReference(table, c) || Roll() < 0.5))];

        private static bool IsKeyOrReference(Table table, Column column) =>
            column == table.Columns[0] || table.ForeignKeys.Any(k => k.Column == column.Name);

        /// <summary>A value for an inserted row <paramref name="k"/> of a VALUES list: keys fresh, the rest as any write's.</summary>
        private Node InsertedValue(Table table, Column column, int k)
        {
            var key = (FreshKey + k).ToString(CultureInfo.InvariantCulture);
            return (table.Name, column.Name) switch
            {
                ("qm.station", "station_id") or ("qm.instrument", "instrument_id") => Node.Text(key),
                ("qm.station", "code") => Node.Text($"'#{k.ToString("D3", CultureInfo.InvariantCulture)}'"),
                ("qm.instrument", "station_id") => Roll() < 0.5 ? Node.Text("NULL") : Node.Text("(SELECT MIN(s.station_id) FROM qm.station AS s)"),
                _ => Value(column, Root(), null),
            };
        }

        /// <summary>A value for a column an INSERT … SELECT writes: keys numbered from a fresh one, so each row has its own.</summary>
        private Node SelectedValue(Table table, Column column, IReadOnlyList<Scoped> scoped, string? instrument, Context context)
        {
            Scoped? Of(Table parent, string key) => scoped.FirstOrDefault(s => s.Origin is { } o && o.Table == parent && o.Column.Name == key);
            return (table.Name, column.Name) switch
            {
                ("qm.station", "station_id") or ("qm.instrument", "instrument_id") => Node.Text($"{FreshKey.ToString(CultureInfo.InvariantCulture)} + {RowNumber}"),
                ("qm.station", "code") => Node.Text($"CONCAT('#', RIGHT(CONCAT('000', {RowNumber}), 3))"),
                ("qm.instrument", "station_id") => Of(Schema.Station, "station_id") is { } station && Roll() < 0.7 ? station.Reference : Node.Text("NULL"),
                ("qm.reading", "instrument_id") => Node.Text($"{instrument}.instrument_id"),
                ("qm.reading", "taken_at") => Node.Text($"DATEADD(second, {RowNumber}, {FreshInstant})"),
                _ => Value(column, context, null),
            };
        }

        // ---- UPDATE -------------------------------------------------------------------------------

        private Node Update()
        {
            // UPDATE alias … FROM the table AS alias, joined or applied to others; only the target's columns are set (4405).
            var table = Pick(Schema.Tables);
            Use("write:update");
            var alias = Alias("t");
            var own = TableScope(table, alias);
            var budget = 1 + Next(MaxSources);
            var (source, scoped) = Source(null, 0, ref budget, (Node.Of(Role.Source, null, $"{table.Name} AS {alias}"), own));
            (source, scoped) = MaybeApplyTop1(source, scoped);
            var context = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 0);
            var set = Node.List("\nSET ", ", ", "", SetColumns(table).Select(c => Node.Of(Role.Fixed, null, $"{alias}.{c.Name} = ", Value(c, context, alias))));
            var where = Roll() < 0.4 ? Node.Optional("\nWHERE ", Predicate(context, 0)) : Node.Empty;
            var others = scoped.Where(s => s.Alias != alias).ToList();
            var output = Output(Pseudo("inserted", table), Pseudo("deleted", table), others, merge: false);
            return Node.Of(Role.Statement, null, "UPDATE ", WriteTop(), alias, set, output, "\nFROM ", source, where, ";");
        }

        /// <summary>An UPDATE through a CTE or a derived table, of one table or of a join whose other columns it only reads.</summary>
        private Node UpdateThrough()
        {
            var table = Pick(Schema.Tables);
            var name = Alias("w");
            var inner = Alias("t");
            var settable = SetColumns(table);
            var columns = table.Columns.Where(c => !c.Computed && (c == table.Columns[0] || settable.Contains(c) || Roll() < 0.3)).ToList();
            var selected = columns.Select(c => $"{inner}.{c.Name}").ToList();
            var from = $"{table.Name} AS {inner}";
            var through = columns.Select(c => new Scoped(name, c.Name, c.Family)).ToList();

            // Through a join: another table's column is read, never written, under a name of its own.
            if (table.ForeignKeys is [var key, ..] && Roll() < 0.3)
            {
                Use("write:through-join");
                var parent = Schema.Named(key.Parent);
                var other = Alias("p");
                var read = Pick(parent.Columns.Where(c => !c.Computed).ToList());
                from += $"\n    {Pick(["INNER JOIN", "LEFT JOIN"])} {parent.Name} AS {other} ON {other}.{key.Key} = {inner}.{key.Column}";
                selected.Add($"{other}.{read.Name} AS x1");
                through.Add(new Scoped(name, "x1", read.Family));
            }

            var limit = Roll() switch
            {
                < 0.4 => $"TOP (1) ",
                < 0.5 => $"TOP ({(2 + Next(2)).ToString(CultureInfo.InvariantCulture)}) ",
                _ => "",
            };
            if (limit.Length > 0)
                Use("write:through-top");
            var order = limit.Length > 0 && Roll() < 0.8 ? $" ORDER BY {inner}.{table.Columns[0].Name}" : "";
            var query = $"SELECT {limit}{string.Join(", ", selected)} FROM {from}{order}";

            var context = new Context(new Scope(through, null), Mode.Row, [], false, false, true, 0);
            var set = Node.List("\nSET ", ", ", "", settable.Select(c => Node.Of(Role.Fixed, null, $"{c.Name} = ", Value(c, context, name))));
            // The joined table's column is no column of the table written, so neither inserted nor deleted has it (404).
            // inserted.* and deleted.* through a join take the joined column in too, so a write through one names its columns.
            var written = through.Where(s => s.Name != "x1").ToList();
            var output = Output(Pseudo("inserted", written), Pseudo("deleted", written), [], merge: false, stars: written.Count == through.Count);
            if (Roll() < 0.6)
            {
                Use("write:update-through-cte");
                return Node.Of(Role.Statement, null, $"WITH {name} AS ({query})\nUPDATE {name}", set, output, ";");
            }

            Use("write:update-through-derived");
            return Node.Of(Role.Statement, null, $"UPDATE {name}", set, output, $"\nFROM ({query}) AS {name};");
        }

        /// <summary>The columns an UPDATE may set: none that is a key, a foreign key, unique, computed or an identity.</summary>
        private List<Column> SetColumns(Table table)
        {
            var settable = table.Columns.Where(c => c.Inserted && c != table.Columns[0] && !table.ForeignKeys.Any(k => k.Column == c.Name)
                && c.Name is not ("code" or "taken_at")).ToList();
            var count = 1 + Next(Math.Min(3, settable.Count));
            return [.. settable.OrderBy(_ => Next(1000)).Take(count).OrderBy(c => table.Columns.ToList().IndexOf(c))];
        }

        // ---- through an APPLY ---------------------------------------------------------------------

        /// <summary>
        /// A write through an <c>APPLY</c> of a parent's children: the rows an applied query returns as the target, whose
        /// <c>TOP</c> limits the rows for each parent row and not the write
        /// (<c>A_row_joined_to_many_is_output_once_and_top_1_limits_only_on_the_written_tables_way</c>); a CTE holding the <c>APPLY</c>, written
        /// through, whose own <c>TOP</c> limits the write; or a <c>TOP</c> derived table as the target with an <c>APPLY</c> of its
        /// parent on its right, whose <c>TOP</c> limits the write too. Only the child is written, and deleted only where no table
        /// refers to it (547); a DELETE through a CTE of a join is refused (4405), so it is only the first.
        /// </summary>
        private Node ThroughApply()
        {
            var (parent, child) = Roll() < 0.5 ? (Schema.Station, Schema.Instrument) : (Schema.Instrument, Schema.Reading);
            var key = child.ForeignKeys.First(k => k.Parent == parent.Name);
            var outer = Alias("t");
            var inner = Alias("c");
            var name = Alias("a");
            var delete = child == Schema.Reading && Roll() < 0.35;
            var settable = SetColumns(child);
            if (delete)
                settable.Clear();
            var columns = child.Columns.Where(c => !c.Computed && (c == child.Columns[0] || c.Name == key.Column || settable.Contains(c) || Roll() < 0.3)).ToList();
            var selected = string.Join(", ", columns.Select(c => $"{inner}.{c.Name}"));
            var kind = Roll() < 0.7 ? "CROSS APPLY" : "OUTER APPLY";
            var link = $"{inner}.{key.Column} {(Roll() < 0.7 ? "=" : Pick(["<=", ">="]))} {outer}.{key.Key}";
            var order = $" ORDER BY {inner}.{child.Columns[0].Name}{(Roll() < 0.5 ? " DESC" : "")}";

            Node Set(IReadOnlyList<Scoped> scoped, string target, string prefix)
            {
                var context = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 0);
                return Node.List("\nSET ", ", ", "", settable.Select(c => Node.Of(Role.Fixed, null, $"{prefix}{c.Name} = ", Value(c, context, target))));
            }

            var roll = Roll();
            if (delete || roll < 0.6)
            {
                Use("write:through-apply");
                var top = Roll() < 0.8 ? "TOP (1) " : "TOP (2) ";
                var through = columns.Select(c => new Scoped(name, c.Name, c.Family)).ToList();
                var others = TableScope(parent, outer);
                List<Scoped> scoped = [.. others, .. through];
                var source = $"\nFROM {parent.Name} AS {outer}\n{kind} (SELECT {top}{selected} FROM {child.Name} AS {inner} WHERE {link}{order}) AS {name}";
                var context = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 0);
                var where = Roll() < 0.3 ? Node.Optional("\nWHERE ", Predicate(context, 0)) : Node.Empty;
                if (delete)
                {
                    Use("write:delete-through-apply");
                    return Node.Of(Role.Statement, null, $"DELETE {name}", Output([], Pseudo("deleted", through), others, merge: false), source, where, ";");
                }

                var set = Set(scoped, name, $"{name}.");
                return Node.Of(Role.Statement, null, $"UPDATE {name}", set, Output(Pseudo("inserted", through), Pseudo("deleted", through), others, merge: false), source, where, ";");
            }

            if (roll < 0.8)
            {
                Use("write:through-cte-of-apply");
                var cte = Alias("w");
                var outerTop = Roll() < 0.6;
                var innerTop = Roll() < 0.5;
                var query = $"SELECT {(outerTop ? "TOP (1) " : "")}{string.Join(", ", columns.Select(c => $"{name}.{c.Name}"))} FROM {parent.Name} AS {outer}"
                    + $" {kind} (SELECT {(innerTop ? "TOP (1) " : "")}{selected} FROM {child.Name} AS {inner} WHERE {link}{(innerTop ? order : "")}) AS {name}"
                    + (outerTop ? $" ORDER BY {outer}.{key.Key}" : "");
                var through = columns.Select(c => new Scoped(cte, c.Name, c.Family)).ToList();
                return Node.Of(Role.Statement, null, $"WITH {cte} AS ({query})\nUPDATE {cte}", Set(through, cte, ""),
                    Output(Pseudo("inserted", through), Pseudo("deleted", through), [], merge: false), ";");
            }

            Use("write:top-target-beside-apply");
            var right = Alias("k");
            var read = Pick(parent.Columns.Where(c => !c.Computed).ToList());
            var target = columns.Select(c => new Scoped(name, c.Name, c.Family)).ToList();
            var beside = new List<Scoped> { new(right, "k1", read.Family) };
            List<Scoped> all = [.. target, .. beside];
            return Node.Of(Role.Statement, null, $"UPDATE {name}", Set(all, name, $"{name}."),
                Output(Pseudo("inserted", target), Pseudo("deleted", target), beside, merge: false),
                $"\nFROM (SELECT TOP (1) {selected} FROM {child.Name} AS {inner}{order}) AS {name}",
                $"\n{kind} (SELECT {outer}.{read.Name} AS k1 FROM {parent.Name} AS {outer} WHERE {outer}.{key.Key} = {name}.{key.Column}) AS {right};");
        }

        // ---- DELETE -------------------------------------------------------------------------------

        private Node Delete()
        {
            // Of the tables no foreign key refers to, so a deleted row is never one another needs (547).
            var table = Pick([Schema.Reading, Schema.Memo]);
            if (Roll() < 0.4)
            {
                Use("write:delete-through-cte");
                var name = Alias("w");
                var inner = Alias("t");
                var columns = table.Columns.Where(c => !c.Computed && (c == table.Columns[0] || Roll() < 0.5)).ToList();
                var limit = Roll() < 0.6 ? "TOP (1) " : "";
                var order = limit.Length > 0 ? $" ORDER BY {inner}.{table.Columns[0].Name}" : "";
                var through = columns.Select(c => new Scoped(name, c.Name, c.Family)).ToList();
                var output = Output([], Pseudo("deleted", through), [], merge: false);
                return Node.Of(Role.Statement, null,
                    $"WITH {name} AS (SELECT {limit}{string.Join(", ", columns.Select(c => $"{inner}.{c.Name}"))} FROM {table.Name} AS {inner}{order})\nDELETE FROM {name}",
                    output, ";");
            }

            Use("write:delete");
            var alias = Alias("t");
            var budget = 1 + Next(MaxSources);
            var (source, scoped) = Source(null, 0, ref budget, (Node.Of(Role.Source, null, $"{table.Name} AS {alias}"), TableScope(table, alias)));
            (source, scoped) = MaybeApplyTop1(source, scoped);
            var context = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 0);
            var where = Roll() < 0.5 ? Node.Optional("\nWHERE ", Predicate(context, 0)) : Node.Empty;
            var others = scoped.Where(s => s.Alias != alias).ToList();
            var deleted = Output([], Pseudo("deleted", table), others, merge: false);
            return Node.Of(Role.Statement, null, "DELETE ", WriteTop(), alias, deleted, "\nFROM ", source, where, ";");
        }

        // ---- MERGE --------------------------------------------------------------------------------

        private Node Merge()
        {
            // Into a table with a key, from a source with one row for each key (8672): the table itself, whose rows all
            // match, or fresh keys, which none do.
            var table = Pick([Schema.Station, Schema.Instrument]);
            Use("write:merge");
            var key = table.Columns[0];
            var target = Alias("m");
            var column = Pick(SetColumns(table));
            var fresh = Roll() < 0.4;
            Node source;
            if (fresh)
            {
                Use("write:merge-fresh-keys");
                var rows = Enumerable.Range(1, 1 + Next(3)).Select(k =>
                    $"({(FreshKey + k).ToString(CultureInfo.InvariantCulture)}, {Pick(Safe[column.Name])})");
                source = Node.Text($"(VALUES {string.Join(", ", rows)}) AS src (k, v)");
            }
            else
            {
                var inner = Alias("s");
                var context = new Context(new Scope(TableScope(table, inner), null), Mode.Row, [], false, false, false, 1);
                var where = Roll() < 0.5 ? Node.Optional(" WHERE ", Predicate(context, 1)) : Node.Empty;
                source = Node.Of(Role.Fixed, null, $"(SELECT {(Roll() < 0.3 ? "TOP (1) " : "")}{inner}.{key.Name} AS k, {inner}.{column.Name} AS v FROM {table.Name} AS {inner}", where, ") AS src");
            }

            var throughCte = !fresh && Roll() < 0.2;
            var actions = new List<Node>();
            if (Roll() < 0.8 || fresh)
            {
                if (Roll() < 0.25)
                {
                    // Only a row no other table refers to (547).
                    Use("write:merge-delete");
                    var child = table == Schema.Station ? "qm.instrument" : "qm.reading";
                    actions.Add(Node.Optional($"\nWHEN MATCHED AND NOT EXISTS (SELECT 1 FROM {child} AS c WHERE c.{key.Name} = {target}.{key.Name}) THEN DELETE"));
                }
                else
                {
                    actions.Add(Node.Optional($"\nWHEN MATCHED THEN UPDATE SET {target}.{column.Name} = src.v"));
                }
            }

            if (!throughCte && (fresh || Roll() < 0.3))
            {
                Use("write:merge-insert");
                var columns = table.Columns.Where(c => c.Inserted && !c.Nullable).ToList();
                var values = columns.Select(c => c == key ? "src.k"
                    : c.Name == "code" ? "CONCAT('#', RIGHT(CONCAT('000', src.k % 1000), 3))"
                    : c == column ? "src.v"
                    : Pick(Safe[c.Name]));
                actions.Add(Node.Optional($"\nWHEN NOT MATCHED THEN INSERT ({string.Join(", ", columns.Select(c => c.Name))}) VALUES ({string.Join(", ", values)})"));
            }

            // A MERGE whose only action is BY SOURCE joins no source row, so its OUTPUT can't read the source (4104).
            var readsSource = actions.Count > 0;
            if (Roll() < 0.15)
            {
                Use("write:merge-by-source");
                actions.Add(Node.Optional($"\nWHEN NOT MATCHED BY SOURCE THEN UPDATE SET {target}.{column.Name} = {Pick(Safe[column.Name])}"));
            }

            if (actions.Count == 0)
            {
                actions.Add(Node.Optional($"\nWHEN MATCHED THEN UPDATE SET {target}.{column.Name} = src.v"));
                readsSource = true;
            }

            var through = throughCte ? [new Scoped(target, key.Name, key.Family), new Scoped(target, column.Name, column.Family)] : TableScope(table, target);
            var output = Output(Pseudo("inserted", through), Pseudo("deleted", through), readsSource ? [new Scoped("src", "k", key.Family)] : [], merge: true);
            var top = WriteTop();
            if (throughCte)
            {
                Use("write:merge-through-cte");
                var name = Alias("w");
                return Node.Of(Role.Statement, null,
                    $"WITH {name} AS (SELECT TOP (1) {key.Name}, {column.Name} FROM {table.Name} ORDER BY {key.Name})\nMERGE ", top, $"{name} AS {target}\nUSING ", source,
                    $" ON {target}.{key.Name} = src.k", Node.List("", "", "", actions), output, ";");
            }

            return Node.Of(Role.Statement, null, "MERGE ", top, $"{table.Name} AS {target}\nUSING ", source, $" ON {target}.{key.Name} = src.k",
                Node.List("", "", "", actions), output, ";");
        }

        // ---- shared -------------------------------------------------------------------------------

        private Node WriteTop()
        {
            var roll = Roll();
            if (roll >= 0.25)
                return Node.Empty;
            Use("write:top");
            return Node.Optional(roll < 0.18 ? "TOP (1) " : $"TOP ({(2 + Next(3)).ToString(CultureInfo.InvariantCulture)}) ");
        }

        /// <summary>
        /// Now and then an APPLY of one row beside the written table, which limits nothing it writes (each row of its left reads
        /// it again). The applied query as what is written is <see cref="ThroughApply"/>'s.
        /// </summary>
        private (Node Node, IReadOnlyList<Scoped> Columns) MaybeApplyTop1(Node source, IReadOnlyList<Scoped> scoped)
        {
            if (Roll() >= 0.3)
                return (source, scoped);
            Use("write:apply-top-1");
            var kind = Roll() < 0.6 ? "CROSS APPLY" : "OUTER APPLY";
            var applied = new Context(new Scope(scoped, null), Mode.Row, [], false, false, true, 1);
            var query = Select(applied, null, 1, ordered: false, setOperand: false, scalar: true);
            var alias = Alias("a");
            return (Node.Of(Role.Source, null, source, $"\n{kind} (", query.Node, $") AS {alias}"),
                [.. scoped, .. query.Columns.Select(c => new Scoped(alias, c.Name, c.Family))]);
        }

        /// <summary>
        /// A value for a written column: NULL where it may be, the column as it was, an expression of its family where no
        /// constraint holds it (cut to its type, and never NULL where it may not be), or a value its constraints accept.
        /// </summary>
        private Node Value(Column column, Context context, string? self)
        {
            var family = column.Family;
            if (column.Nullable && Roll() < 0.15)
                return Null(family);
            if (self is not null && Roll() < 0.25)
                return Node.Expr(family, $"{self}.{column.Name}");
            if (Free.Contains(column.Name) && Roll() < 0.5)
            {
                var value = Expression(context, family, MaxDepth - 1);
                var typed = family is Family.String or Family.Binary ? Node.Expr(family, "CAST(", value, $" AS {column.Type})") : value;
                return column.Nullable ? typed : Node.Expr(family, "ISNULL(", typed, $", {Safe[column.Name][0]})");
            }

            return Node.Expr(family, Pick(Safe[column.Name]));
        }

        /// <summary>The OUTPUT of a write, or now and then none: columns of inserted, deleted and the write's other sources.</summary>
        private Node Output(IReadOnlyList<Scoped> inserted, IReadOnlyList<Scoped> deleted, IReadOnlyList<Scoped> others, bool merge, bool stars = true)
        {
            if (!merge && Roll() < 0.1)
            {
                Use("write:no-output");
                return Node.Empty;
            }

            Use("write:output");
            var star = new List<string>();
            if (inserted.Count > 0)
                star.Add("inserted.*");
            if (deleted.Count > 0)
                star.Add("deleted.*");
            if (!merge && Roll() < 0.15 && stars)
            {
                Use("write:output-star");
                return Node.Optional("\nOUTPUT " + Pick(star));
            }

            var readable = inserted.Concat(deleted).Concat(others).ToList();
            var context = new Context(new Scope(readable, null), Mode.Row, [], false, false, false, 1);
            var items = new List<Node>();
            if (merge)
                items.Add(Node.Text("$action AS c1"));
            var count = 1 + Next(4);
            for (var i = items.Count; i < count + (merge ? 1 : 0); i++)
            {
                var name = $" AS c{(i + 1).ToString(CultureInfo.InvariantCulture)}";
                var column = Pick(readable);
                items.Add(Roll() < 0.75
                    ? Node.Of(Role.Fixed, null, column.Reference, name)
                    : Node.Of(Role.Fixed, null, Expression(context, column.Family, MaxDepth - 1), name));
            }

            return Node.Optional("\nOUTPUT ", Node.List("", ", ", "", items));
        }

        private static List<Scoped> TableScope(Table table, string alias) =>
            [.. table.Columns.Select(c => new Scoped(alias, c.Name, c.Family, (table, c)))];

        /// <summary>The columns of <c>inserted</c> or <c>deleted</c>: the target's, or those of the CTE or derived table written through.</summary>
        private static List<Scoped> Pseudo(string name, Table table) => [.. table.Columns.Select(c => new Scoped(name, c.Name, c.Family))];

        private static List<Scoped> Pseudo(string name, IEnumerable<Scoped> through) => [.. through.Select(c => new Scoped(name, c.Name, c.Family))];
    }
}
