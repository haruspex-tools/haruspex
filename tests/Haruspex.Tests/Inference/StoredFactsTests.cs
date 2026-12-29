using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What a declared temporary table or table variable holds: the join of every value its writes stored, each converted to the
/// column's type, met with its declaration. Observed in the differential tests' <c>StoredFactsObservationTests</c>; decision 0155.
/// </summary>
public class StoredFactsTests
{
    private const string Orders = """
        CREATE SCHEMA shop;
        GO
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            status varchar(10) COLLATE Latin1_General_BIN2 NOT NULL,
            total decimal(9,2) NOT NULL,
            note nvarchar(40) NULL);
        """;

    private static IrDocument Procedure(string body, params string[] others) =>
        InferProcedure.Infer("dbo.p", [("o.sql", Orders), .. others.Select((sql, i) => ($"q{i}.sql", sql)), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}")]);

    private static IrDocument Procedure(SessionOptions session, string body) =>
        InferProcedure.Infer("dbo.p", session, ("o.sql", Orders), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    private static IrScalar Scalar(IrDocument doc, string name)
    {
        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dbo.p");
        return Assert.IsType<IrScalar>(Field(doc, name).Type);
    }

    /// <summary>The value set of a column, its match and its items, in any order: the order a set lists them in claims nothing.</summary>
    private static void Holds(IrDocument doc, string name, IrValueMatch match, params string[] items)
    {
        var set = Assert.IsType<IrValueSet>(Scalar(doc, name).Facets?.Values);
        Assert.Equal(match, set.Match);
        Assert.Equal(items.Order(StringComparer.Ordinal), set.Items.Select(i => i.Text).Order(StringComparer.Ordinal));
    }

    private static void NoSet(IrDocument doc, string name) => Assert.Null(Scalar(doc, name).Facets?.Values);

    // ---- what starts the table --------------------------------------------------------------------------------------

    [Fact]
    public void A_table_variable_holds_each_value_its_inserts_stored_converted_and_null_for_a_column_left_out()
    {
        var doc = Procedure("""
            DECLARE @lines TABLE (kind varchar(20) NULL, amount decimal(9, 2) NOT NULL, code char(4) NULL);
            INSERT @lines (kind, amount, code) SELECT 'goods', o.total, 'G' FROM shop.orders AS o;
            INSERT @lines (kind, amount) VALUES ('carriage', 4.5);
            SELECT l.kind, l.amount, l.code FROM @lines AS l;
            """);

        Holds(doc, "kind", IrValueMatch.Exact, "carriage", "goods");
        Assert.False(Field(doc, "kind").Nullable);
        Assert.Equal(new IrDigits(9, 2, Scalar(doc, "amount").Facets!.Digits!.From), Scalar(doc, "amount").Facets!.Digits);
        NoSet(doc, "amount");
        Holds(doc, "code", IrValueMatch.Exact, "G   ");
        Assert.True(Field(doc, "code").Nullable);
    }

    [Fact]
    public void A_table_variable_nothing_was_written_to_reads_as_its_declaration()
    {
        var doc = Procedure("DECLARE @t TABLE (kind varchar(20) NULL); SELECT t.kind FROM @t AS t;");

        Assert.True(Field(doc, "kind").Nullable);
        NoSet(doc, "kind");
    }

    [Fact]
    public void A_temporary_table_the_body_creates_holds_what_its_inserts_stored()
    {
        var doc = Procedure("""
            CREATE TABLE #t (kind nvarchar(20) NULL, n int NULL);
            INSERT #t (kind, n) VALUES (N'goods', 1), (N'carriage', 2);
            SELECT t.kind, t.n FROM #t AS t;
            """);

        Holds(doc, "kind", IrValueMatch.Exact, "carriage", "goods");
        Holds(doc, "n", IrValueMatch.Exact, "1", "2");
        Assert.False(Field(doc, "kind").Nullable);
        Assert.False(Field(doc, "n").Nullable);
    }

    [Fact]
    public void A_callers_temporary_table_is_not_known_to_a_procedure_read_alone()
    {
        var doc = Procedure("INSERT #t (kind) VALUES ('goods'); SELECT t.kind FROM #t AS t;");

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Reason == IrUnknownReason.CallerTempTable);
    }

    [Fact]
    public void A_not_null_column_is_never_null_whatever_is_written()
    {
        // A null written to it fails the insert (515).
        var doc = Procedure("DECLARE @t TABLE (k varchar(5) NOT NULL); INSERT @t (k) SELECT o.note FROM shop.orders AS o; SELECT t.k FROM @t AS t;");

        Assert.False(Field(doc, "k").Nullable);
    }

    // ---- what an insert stores: the value converted ------------------------------------------------------------------

    [Theory]
    [InlineData("DECLARE @t TABLE (c char(4) NULL)", "@t", IrValueMatchName.Exact, "G   ")]
    [InlineData("CREATE TABLE #t (c char(4) NOT NULL)", "#t", IrValueMatchName.Exact, "G   ")]
    [InlineData("CREATE TABLE #t (c char(4) NULL)", "#t", IrValueMatchName.Exact, "G|G   ")]
    [InlineData("CREATE TABLE #t (c varchar(4) NOT NULL)", "#t", IrValueMatchName.Exact, "G")]
    [InlineData("DECLARE @t TABLE (c nchar(3) NULL)", "@t", IrValueMatchName.Exact, "G  ")]
    public void A_string_is_stored_padded_to_a_fixed_length_and_a_temporary_table_may_lose_its_trailing_spaces(string declare, string table, IrValueMatchName match, string items)
    {
        // A temporary table made under the caller's ANSI_PADDING off may cut trailing spaces, and never adds any: each item as
        // stored and without them (decision 0229).
        var doc = Procedure($"{declare}; INSERT {table} (c) VALUES ('G'); SELECT t.c FROM {table} AS t;");

        Holds(doc, "c", match == IrValueMatchName.Exact ? IrValueMatch.Exact : IrValueMatch.Padded, items.Split('|'));
    }

    [Theory]
    [InlineData("CREATE TABLE #t (c varchar(4) NULL)", "#t", "'   '", " |   ")]
    [InlineData("CREATE TABLE #t (c varchar(4) NULL)", "#t", "' '", " ")]
    [InlineData("CREATE TABLE #t (c varchar(4) NULL)", "#t", "''", "")]
    [InlineData("CREATE TABLE #t (c char(3) NULL)", "#t", "''", " |   ")]
    [InlineData("CREATE TABLE #t (c char(3) NOT NULL)", "#t", "''", "   ")]
    [InlineData("CREATE TABLE #t (c nvarchar(4) NULL)", "#t", "N'   '", "   ")]
    [InlineData("DECLARE @t TABLE (c varchar(4) NULL)", "@t", "'   '", " |   ")]
    [InlineData("DECLARE @t TABLE (c varchar(max) NULL)", "@t", "'   '", " |   ")]
    [InlineData("DECLARE @t TABLE (c nvarchar(4) NULL)", "@t", "N'   '", "   ")]
    public void A_value_of_spaces_alone_is_stored_whole_or_as_one_space(string declare, string table, string value, string items)
    {
        // Observed: A_temporary_table_keeps_one_space_of_a_value_of_spaces_alone_under_the_callers_ansi_padding_off, and, for a table variable,
        // A_conversion_to_varchar_cuts_trailing_spaces_under_the_callers_ansi_padding_off.
        var doc = Procedure($"{declare}; INSERT {table} (c) VALUES ({value}); SELECT t.c FROM {table} AS t;");

        Holds(doc, "c", IrValueMatch.Exact, items.Split('|'));
    }

    [Fact]
    public void An_exact_set_and_a_padded_set_stored_in_one_column_hold_as_one_padded_set()
    {
        // The literal's set is exact, each item with and without its trailing spaces; the filter's is padded. Each item of the
        // exact set is an item of the padded one followed by spaces, so the column keeps a padded set (decision 0229).
        var doc = Procedure("""
            CREATE TABLE #t (kind varchar(20) NOT NULL);
            INSERT #t (kind) VALUES ('goods ');
            INSERT #t (kind) SELECT o.status FROM shop.orders AS o WHERE o.status IN ('open', 'shut');
            SELECT t.kind FROM #t AS t;
            """);

        Holds(doc, "kind", IrValueMatch.Padded, "goods", "open", "shut");
    }

    [Fact]
    public void A_string_too_long_is_stored_cut_short()
    {
        // With ANSI_WARNINGS on the insert fails (2628), and off it stores the string cut short: either way 'abc' is what is stored.
        var doc = Procedure("DECLARE @t TABLE (v varchar(3) NULL); INSERT @t (v) VALUES ('abcdef'), ('xy'); SELECT t.v FROM @t AS t;");

        Holds(doc, "v", IrValueMatch.Exact, "abc", "xy");
    }

    [Fact]
    public void A_string_too_long_is_stored_cut_short_under_the_callers_ansi_warnings_off()
    {
        var doc = Procedure(new SessionOptions(AnsiWarnings: false), "DECLARE @t TABLE (v varchar(3) NULL); INSERT @t (v) VALUES ('abcdef'); SELECT t.v FROM @t AS t;");

        Holds(doc, "v", IrValueMatch.Exact, "abc");
    }

    [Theory]
    [InlineData("d decimal(5,2)", "7", "7")]
    [InlineData("d decimal(5,2)", "4.565", "4.57")]
    [InlineData("d decimal(5,2)", "-4.565", "-4.57")]
    [InlineData("d decimal(5,2)", "99.995", "100")]
    [InlineData("d int", "4.7", "4")]
    [InlineData("d int", "-4.7", "-4")]
    public void A_number_is_stored_rounded_to_the_columns_places_or_truncated_into_an_integer(string column, string literal, string stored)
    {
        var doc = Procedure($"DECLARE @t TABLE ({column} NULL); INSERT @t (d) VALUES ({literal}); SELECT t.d FROM @t AS t;");

        Holds(doc, "d", IrValueMatch.Exact, stored);
    }

    [Fact]
    public void Two_numbers_that_round_to_one_are_one_item()
    {
        var doc = Procedure("DECLARE @t TABLE (d decimal(5,2) NULL); INSERT @t (d) VALUES (4.565), (4.57); SELECT t.d FROM @t AS t;");

        Holds(doc, "d", IrValueMatch.Exact, "4.57");
    }

    [Fact]
    public void A_rounding_may_be_null_unless_the_callers_session_rules_it_out()
    {
        // NULL only under NUMERIC_ROUNDABORT on with ANSI_WARNINGS and ARITHABORT off; undeclared, it may be.
        const string Body = "DECLARE @t TABLE (d decimal(5,2) NULL); INSERT @t (d) VALUES (4.565); SELECT t.d FROM @t AS t;";

        Assert.Contains(IrNullRule.PrecisionLoss, Rules(Procedure(Body), "d"));
        Assert.False(Field(Procedure(new SessionOptions(NumericRoundAbort: false), Body), "d").Nullable);
        Assert.False(Field(Procedure(new SessionOptions(AnsiWarnings: true), Body), "d").Nullable);
    }

    [Fact]
    public void A_char_set_stored_is_met_with_what_a_filter_proves_when_it_is_read()
    {
        // A table variable's string column is read for numbers only by a filter (its collation isn't tracked), so the stored set
        // stands; a filter on the column it was read from first narrows it.
        var doc = Procedure("""
            DECLARE @t TABLE (c char(4) NULL);
            INSERT @t (c) VALUES ('ab'), ('cd');
            SELECT t.c, CASE t.c WHEN 'AB' THEN 1 ELSE 2 END AS k FROM @t AS t WHERE t.c = 'AB';
            """);

        Holds(doc, "c", IrValueMatch.Exact, "ab  ", "cd  ");
        Assert.False(Field(doc, "c").Nullable);

        // The stored set is exact, but the CASE compares under the column's collation, where 'ab  ' may equal 'AB': it is not
        // decided by the set, so both results stay.
        Holds(doc, "k", IrValueMatch.Exact, "1", "2");
    }

    [Fact]
    public void A_number_that_overflows_is_left_out_and_may_be_null_unless_the_callers_make_it_an_error()
    {
        const string Body = "DECLARE @t TABLE (d decimal(5,2) NULL); INSERT @t (d) VALUES (12345), (7); SELECT t.d FROM @t AS t;";

        var unknown = Procedure(Body);
        Holds(unknown, "d", IrValueMatch.Exact, "7");
        Assert.Contains(IrNullRule.ArithmeticOverflow, Rules(unknown, "d"));

        var declared = Procedure(new SessionOptions(AnsiWarnings: true), Body);
        Holds(declared, "d", IrValueMatch.Exact, "7");
        Assert.False(Field(declared, "d").Nullable);
    }

    // ---- a column with a CHECK ------------------------------------------------------------------------------------------

    private const string Ranged = "CREATE TABLE shop.ranged (n int NOT NULL CHECK (n BETWEEN 10 AND 20), d decimal(5,2) NOT NULL CHECK (d BETWEEN 10 AND 20));";

    private const string Zero = "CREATE PROCEDURE shop.zero AS SELECT 0 AS c;";

    // A number is judged against its type's bounds, never the CHECK's: the CHECK's range isn't the type's, so without the type's own
    // every number written looked like one outside the type, stored as no value. Each writes 0, then the numbers 10 to 20.
    [Theory]
    [InlineData("DECLARE @t TABLE (c int NOT NULL CHECK (c >= 0)); INSERT @t VALUES (0); INSERT @t SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM @t AS t;")]
    [InlineData("CREATE TABLE #t (c int NOT NULL CHECK (c >= 0)); INSERT #t VALUES (0); INSERT #t SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c bigint NOT NULL CHECK (c >= 0)); INSERT #t VALUES (0); INSERT #t SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c decimal(5,2) NOT NULL CHECK (c >= 0)); INSERT #t VALUES (0); INSERT #t SELECT r.d FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c int NOT NULL CHECK (c >= 0)); INSERT #t SELECT r.n FROM shop.ranged AS r; UPDATE #t SET c = 0 WHERE c = 15; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c int NOT NULL CHECK (c >= 0)); INSERT #t EXEC shop.zero; INSERT #t SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c int NOT NULL DEFAULT 0 CHECK (c >= 0), o int NULL); INSERT #t (o) VALUES (1); INSERT #t (c) SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    [InlineData("CREATE TABLE #t (c int NOT NULL CHECK (c >= 0)); MERGE #t AS t USING (SELECT 1 AS n) AS s ON 1 = 0 WHEN NOT MATCHED THEN INSERT (c) VALUES (0); INSERT #t SELECT r.n FROM shop.ranged AS r; SELECT t.c FROM #t AS t;")]
    public void A_number_written_to_a_column_whose_check_gives_a_range_is_one_it_holds(string body)
    {
        var facets = Scalar(Procedure(body, Ranged, Zero), "c").Facets!;

        Assert.Null(facets.Values);
        Assert.Equal(("0", true), (facets.Min!.Value, facets.Min.Inclusive));
    }

    [Fact]
    public void Numbers_written_to_a_column_whose_check_gives_a_range_are_the_set_it_holds()
    {
        // As in a column without the CHECK.
        var doc = Procedure("CREATE TABLE #t (c int NOT NULL CHECK (c BETWEEN 1 AND 5)); INSERT #t VALUES (1); INSERT #t VALUES (3); SELECT t.c FROM #t AS t;");

        Holds(doc, "c", IrValueMatch.Exact, "1", "3");
    }

    // The lowest and the highest are numbers of the type too: dropped, the column would claim only the other one.
    [Theory]
    [InlineData("tinyint", "0", "255")]
    [InlineData("smallint", "-32768", "32767")]
    [InlineData("int", "-2147483648", "2147483647")]
    [InlineData("bigint", "-9223372036854775808", "9223372036854775807")]
    [InlineData("decimal(5,2)", "-999.99", "999.99")]
    [InlineData("numeric(3,0)", "-999", "999")]
    public void The_lowest_and_the_highest_number_of_a_type_are_ones_a_column_with_a_check_holds(string type, string lowest, string highest)
    {
        // Written as decimals: the integer -2147483648 is an int of no set of its own.
        static string Written(string number) => number.Contains('.', StringComparison.Ordinal) ? number : number + ".0";
        var doc = Procedure($"""
            CREATE TABLE #t (c {type} NOT NULL CHECK (c BETWEEN {lowest} AND {highest}));
            INSERT #t VALUES ({Written(lowest)});
            INSERT #t VALUES ({Written(highest)});
            SELECT t.c FROM #t AS t;
            """);

        Holds(doc, "c", IrValueMatch.Exact, lowest, highest);
    }

    [Fact]
    public void A_number_written_once_the_check_is_off_joins_those_written_before()
    {
        const string Before = "CREATE TABLE #t (c int NOT NULL CONSTRAINT ck CHECK (c BETWEEN 1 AND 5)); INSERT #t VALUES (1); ALTER TABLE #t ";

        Holds(Procedure(Before + "NOCHECK CONSTRAINT ALL; INSERT #t VALUES (99); SELECT t.c FROM #t AS t;"), "c", IrValueMatch.Exact, "1", "99");
        Holds(Procedure(Before + "DROP CONSTRAINT ck; INSERT #t VALUES (99); SELECT t.c FROM #t AS t;"), "c", IrValueMatch.Exact, "1", "99");
    }

    /// <summary>
    /// <c>ALTER TABLE … SWITCH</c> moves the rows of one temporary table into another, which must be empty, so what the body wrote to the other says nothing of what it holds
    /// (observed: A_switch_moves_every_row_of_one_temporary_table_into_another). The table they left is empty, which isn't followed either.
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE #a SWITCH TO #t;")]
    [InlineData("ALTER TABLE #a SWITCH PARTITION 1 TO #t PARTITION 1;")]
    [InlineData("ALTER TABLE #a SWITCH TO #t WITH (WAIT_AT_LOW_PRIORITY (MAX_DURATION = 0 MINUTES, ABORT_AFTER_WAIT = NONE));")]
    [InlineData("ALTER TABLE tempdb..#a SWITCH TO tempdb.dbo.[#T];")]
    [InlineData("IF @@SPID > 50 ALTER TABLE #a SWITCH TO #t;")]
    [InlineData("EXEC dbo.switches;")]
    [InlineData("EXEC dbo.outside;")]
    [InlineData("EXEC dbo.again 1;")]
    [InlineData("INSERT shop.fires VALUES (1);")]
    public void What_a_switch_moves_into_a_temporary_table_is_not_known(string moves)
    {
        string[] others =
        [
            "CREATE PROCEDURE dbo.switches AS ALTER TABLE #a SWITCH TO #t;",
            "CREATE PROCEDURE dbo.outside AS EXEC dbo.switches;",
            "CREATE PROCEDURE dbo.again @left int AS IF @left > 0 BEGIN SET @left = @left - 1; EXEC dbo.again @left; END; ELSE ALTER TABLE #a SWITCH TO #t;",
            "CREATE TABLE shop.fires (n int NOT NULL);",
            "CREATE TRIGGER shop.fired ON shop.fires AFTER INSERT AS ALTER TABLE #a SWITCH TO #t;",
        ];
        const string tables = "CREATE TABLE #t (n int NULL, s varchar(5) NULL); INSERT #t VALUES (1, 'one'); DELETE #t; CREATE TABLE #a (n int NULL, s varchar(5) NULL); INSERT #a VALUES (NULL, 'two');";

        foreach (var name in new[] { "n", "s" })
        {
            Assert.IsType<IrUnknownType>(Field(Procedure($"{tables} {moves} SELECT t.n, t.s FROM #t AS t;", others), name).Type);
            Assert.IsType<IrUnknownType>(Field(Procedure($"{tables} {moves} SELECT a.n, a.s FROM #a AS a;", others), name).Type);
        }
    }

    /// <summary>A place that names a temporary table and changes none of the values it holds keeps them.</summary>
    [Theory]
    [InlineData("SET IDENTITY_INSERT #t ON; SET IDENTITY_INSERT #t OFF;")]
    [InlineData("CREATE TABLE #other (n int NOT NULL REFERENCES #t (n));")]
    [InlineData("CREATE INDEX ix ON #t (n); ALTER INDEX ix ON #t DISABLE; DROP INDEX ix ON #t;")]
    [InlineData("CREATE INDEX ix ON #t (n); DROP INDEX #t.ix;")]
    [InlineData("ALTER TABLE #t NOCHECK CONSTRAINT ALL;")]
    [InlineData("TRUNCATE TABLE #t;")]
    [InlineData("SELECT x.n INTO #copy FROM #t AS x; DROP TABLE #copy;")]
    [InlineData("IF EXISTS (SELECT 1 FROM #t) DELETE #t;")]
    public void A_statement_that_names_a_temporary_table_and_changes_no_value_in_it_keeps_them(string names) =>
        Holds(Procedure($"CREATE TABLE #t (id int IDENTITY NOT NULL, n int NOT NULL PRIMARY KEY); INSERT #t (n) VALUES (7); {names} SELECT t.n FROM #t AS t;"), "n", IrValueMatch.Exact, "7");

    [Fact]
    public void A_switch_between_two_temporary_tables_leaves_a_third_as_it_was()
    {
        const string body = """
            CREATE TABLE #kept (n int NOT NULL); INSERT #kept VALUES (7);
            CREATE TABLE #t (n int NULL); CREATE TABLE #a (n int NULL); INSERT #a VALUES (NULL);
            ALTER TABLE #a SWITCH TO #t;
            SELECT k.n FROM #kept AS k;
            """;

        Holds(Procedure(body), "n", IrValueMatch.Exact, "7");
    }

    [Fact]
    public void A_nullable_char_or_binary_of_a_temporary_table_keeps_only_a_greatest_length_once_written()
    {
        // The caller's ANSI_PADDING off may have cut its padding, so what is taken from the type for a number is only its bounds.
        var doc = Procedure("""
            CREATE TABLE #t (c char(4) NULL, b binary(4) NULL);
            INSERT #t (c, b) SELECT o.status, CAST(o.status AS varbinary(4)) FROM shop.orders AS o;
            SELECT t.c, t.b FROM #t AS t;
            """);

        Assert.False(Scalar(doc, "c").Facets!.Length!.IsFixed);
        Assert.False(Scalar(doc, "b").Facets!.Length!.IsFixed);
    }

    [Fact]
    public void A_character_a_code_page_may_lack_proves_no_value_into_varchar_but_does_into_nvarchar()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (v varchar(5) NULL, n nvarchar(5) NULL);
            INSERT @t (v, n) VALUES (N'é', N'é');
            SELECT t.v, t.n FROM @t AS t;
            """);

        NoSet(doc, "v");
        Holds(doc, "n", IrValueMatch.Exact, "é");
    }

    [Fact]
    public void A_date_keeps_its_type_and_its_nullability_but_no_value()
    {
        var doc = Procedure("DECLARE @t TABLE (d date NULL); INSERT @t (d) VALUES (SYSDATETIME()); SELECT t.d FROM @t AS t;");

        Assert.Equal("date", Scalar(doc, "d").Sql);
        Assert.False(Field(doc, "d").Nullable);
    }

    // ---- omitted columns ----------------------------------------------------------------------------------------------

    [Fact]
    public void An_omitted_column_stores_its_default_or_null_or_its_next_identity()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (id int IDENTITY(5, 1), a varchar(10) NULL DEFAULT 'dflt', b varchar(10) NULL, c datetime2 NULL DEFAULT SYSDATETIME(), k varchar(5) NULL);
            INSERT @t (k) VALUES ('x');
            SELECT t.id, t.a, t.b, t.c FROM @t AS t;
            """);

        Assert.False(Field(doc, "id").Nullable);
        Holds(doc, "a", IrValueMatch.Exact, "dflt");
        Assert.False(Field(doc, "a").Nullable);
        Assert.True(Field(doc, "b").Nullable);
        Assert.False(Field(doc, "c").Nullable);
    }

    [Fact]
    public void Default_values_store_every_columns_default()
    {
        var doc = Procedure("DECLARE @t TABLE (a varchar(10) NULL DEFAULT 'dflt', b int NULL); INSERT @t DEFAULT VALUES; SELECT t.a, t.b FROM @t AS t;");

        Holds(doc, "a", IrValueMatch.Exact, "dflt");
        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void A_null_left_out_keeps_the_values_the_column_has_when_it_is_not_null()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(5) NULL, code varchar(4) NULL);
            INSERT @t (k) VALUES ('x');
            INSERT @t (k, code) VALUES ('y', 'G');
            SELECT t.code FROM @t AS t;
            """);

        Holds(doc, "code", IrValueMatch.Exact, "G");
        Assert.True(Field(doc, "code").Nullable);
    }

    // ---- paths, loops and later writes -------------------------------------------------------------------------------

    [Fact]
    public void Inserts_on_two_paths_are_joined()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(5) NULL);
            IF @@ROWCOUNT = 0 INSERT @t (k) VALUES ('a'); ELSE INSERT @t (k) VALUES ('b');
            SELECT t.k FROM @t AS t;
            """);

        Holds(doc, "k", IrValueMatch.Exact, "a", "b");
    }

    [Fact]
    public void A_path_that_inserts_nothing_adds_nothing_to_what_the_other_stored()
    {
        // A table that holds no row on one path joins as nothing there, not as its declaration.
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(5) NULL);
            IF @@ROWCOUNT = 0 INSERT @t (k) VALUES ('a');
            SELECT t.k FROM @t AS t;
            """);

        Holds(doc, "k", IrValueMatch.Exact, "a");
        Assert.False(Field(doc, "k").Nullable);
    }

    [Fact]
    public void An_insert_in_a_loop_is_joined_for_every_pass()
    {
        // The first pass copies 'a' into @b; only a later one copies the 'b' the first wrote into @a.
        var doc = Procedure("""
            DECLARE @a TABLE (k varchar(5) NULL); DECLARE @b TABLE (k varchar(5) NULL); DECLARE @i int = 0;
            INSERT @a (k) VALUES ('a');
            WHILE @i < 3 BEGIN INSERT @b (k) SELECT x.k FROM @a AS x; INSERT @a (k) VALUES ('b'); SET @i += 1; END;
            SELECT b.k FROM @b AS b;
            """);

        Holds(doc, "k", IrValueMatch.Exact, "a", "b");
    }

    [Theory]
    [InlineData("DECLARE @t TABLE (k varchar(5) NULL)", "@t")]
    [InlineData("CREATE TABLE #t (k nvarchar(5) NULL)", "#t")]
    public void An_update_after_the_inserts_joins_what_it_stores(string declare, string table)
    {
        var doc = Procedure($"{declare}; INSERT {table} (k) VALUES ('a'); UPDATE {table} SET k = NULL WHERE k = 'a'; UPDATE {table} SET k = 'c'; SELECT t.k FROM {table} AS t;");

        Holds(doc, "k", IrValueMatch.Exact, "a", "c");
        Assert.True(Field(doc, "k").Nullable);
    }

    [Fact]
    public void An_update_of_a_table_with_no_row_changes_nothing()
    {
        var doc = Procedure("DECLARE @t TABLE (k varchar(5) NULL); UPDATE @t SET k = 'c'; INSERT @t (k) VALUES ('a'); SELECT t.k FROM @t AS t;");

        Holds(doc, "k", IrValueMatch.Exact, "a");
    }

    [Fact]
    public void A_merge_and_an_output_into_store_their_rows()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(8) NULL); DECLARE @u TABLE (k varchar(8) NULL);
            MERGE @t AS t USING shop.orders AS o ON 1 = 0 WHEN NOT MATCHED THEN INSERT (k) VALUES ('merged');
            UPDATE @t SET k = 'updated' OUTPUT 'output' INTO @u (k);
            SELECT t.k, u.k AS v FROM @t AS t CROSS JOIN @u AS u;
            """);

        Holds(doc, "k", IrValueMatch.Exact, "merged", "updated");
        Holds(doc, "v", IrValueMatch.Exact, "output");
    }

    [Fact]
    public void A_write_through_a_cte_stores_the_declaration()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(5) NULL);
            INSERT @t (k) VALUES ('a');
            WITH c AS (SELECT t.k FROM @t AS t) UPDATE c SET k = 'b';
            SELECT t.k FROM @t AS t;
            """);

        NoSet(doc, "k");
        Assert.True(Field(doc, "k").Nullable);
    }

    [Fact]
    public void A_table_variable_keeps_what_it_stored_through_a_rollback()
    {
        // A rollback leaves a table variable's rows (observed), and rows only leave, so what it holds still holds.
        var doc = Procedure("""
            DECLARE @t TABLE (k varchar(5) NULL);
            BEGIN TRANSACTION; INSERT @t (k) VALUES ('a'); ROLLBACK;
            SELECT t.k FROM @t AS t;
            """);

        Holds(doc, "k", IrValueMatch.Exact, "a");
    }

    [Fact]
    public void A_filters_values_pass_into_what_is_stored()
    {
        var doc = Procedure("""
            DECLARE @t TABLE (s varchar(10) NULL);
            INSERT @t (s) SELECT o.status FROM shop.orders AS o WHERE o.status IN ('open', 'shut');
            SELECT t.s FROM @t AS t;
            """);

        Holds(doc, "s", IrValueMatch.Padded, "open", "shut");
        Assert.False(Field(doc, "s").Nullable);
    }

    // ---- PIVOT and UNPIVOT over what was stored ---------------------------------------------------------------------

    [Fact]
    public void A_pivot_over_a_filled_table_variable_groups_by_what_was_stored()
    {
        // The grouping column is read as the input holds it (decision 0154), so its stored set holds there too.
        var doc = Procedure("""
            DECLARE @t TABLE (region varchar(10) NULL, kind varchar(10) NULL, amount int NULL);
            INSERT @t (region, kind, amount) VALUES ('north', 'goods', 1), ('south', 'carriage', 2);
            SELECT p.region, p.goods FROM @t AS t PIVOT (SUM(amount) FOR kind IN (goods, carriage)) AS p;
            """);

        Holds(doc, "region", IrValueMatch.Exact, "north", "south");
        Assert.False(Field(doc, "region").Nullable);
        Assert.True(Field(doc, "goods").Nullable);
    }

    [Fact]
    public void An_unpivot_over_a_filled_table_variable_holds_what_its_columns_stored()
    {
        // UNPIVOT leaves out a NULL cell, and its value column is any of the unpivoted columns' values.
        var doc = Procedure("""
            DECLARE @t TABLE (id int NOT NULL, a varchar(5) NULL, b varchar(5) NULL);
            INSERT @t (id, a, b) VALUES (1, 'x', NULL), (2, NULL, 'y');
            SELECT u.id, u.val FROM @t AS t UNPIVOT (val FOR attr IN (a, b)) AS u;
            """);

        Holds(doc, "id", IrValueMatch.Exact, "1", "2");
        Assert.False(Field(doc, "val").Nullable);
    }

    // ---- calls --------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_callee_writing_its_callers_temporary_table_stores_in_it()
    {
        var doc = Procedure(
            "CREATE TABLE #t (k varchar(8) NULL); INSERT #t (k) VALUES ('caller'); EXEC dbo.q; SELECT t.k FROM #t AS t;",
            "CREATE PROCEDURE dbo.q AS INSERT #t (k) VALUES ('callee');");

        // A temporary table's varchar may lose trailing spaces under the caller's ANSI_PADDING off; neither item has any.
        Holds(doc, "k", IrValueMatch.Exact, "callee", "caller");
    }

    [Theory]
    [InlineData("DECLARE @t TABLE (k char(4) NULL, n decimal(5,2) NULL)", "@t")]
    [InlineData("CREATE TABLE #t (k char(4) NOT NULL, n decimal(5,2) NULL)", "#t")]
    public void Insert_exec_stores_the_callees_columns_by_position_converted(string declare, string table)
    {
        var doc = Procedure(
            $"{declare}; INSERT {table} (k, n) EXEC dbo.q; SELECT t.k, t.n FROM {table} AS t;",
            "CREATE PROCEDURE dbo.q @which int = 1 AS SELECT IIF(@which = 1, 'G', 'carriage') AS a, IIF(@which = 1, 7, 12345) AS b;");

        Holds(doc, "k", IrValueMatch.Exact, "carr", "G   ");
        Holds(doc, "n", IrValueMatch.Exact, "7");

        // An overflow fails INSERT … EXEC whatever the callers' options (observed), so it makes no NULL.
        Assert.DoesNotContain(IrNullRule.ArithmeticOverflow, Rules(doc, "n"));
    }

    [Fact]
    public void Insert_exec_of_a_callee_whose_results_are_not_known_stores_the_declaration()
    {
        var doc = Procedure("DECLARE @t TABLE (k varchar(8) NOT NULL); INSERT @t (k) VALUES ('a'); INSERT @t (k) EXEC ('SELECT 1'); SELECT t.k FROM @t AS t;");

        NoSet(doc, "k");
        Assert.False(Field(doc, "k").Nullable);
    }

    [Fact]
    public void Insert_exec_of_a_callee_that_also_runs_a_call_not_followed_stores_the_declaration()
    {
        // The dynamic SQL's rows go into the table too, and they are not known.
        var doc = Procedure(
            "DECLARE @t TABLE (k varchar(8) NOT NULL); INSERT @t (k) EXEC dbo.q; SELECT t.k FROM @t AS t;",
            "CREATE PROCEDURE dbo.q AS SELECT 'known' AS k; EXEC (N'SELECT ''other'' AS k');");

        NoSet(doc, "k");
        Assert.False(Field(doc, "k").Nullable);
    }

    [Fact]
    public void Insert_exec_of_a_callee_that_declares_its_call_s_sets_stores_the_declared_columns()
    {
        var doc = Procedure(
            "DECLARE @t TABLE (k varchar(8) NULL); INSERT @t (k) EXEC dbo.r; SELECT t.k FROM @t AS t;",
            "CREATE PROCEDURE dbo.q AS SELECT o.status FROM shop.orders AS o;",
            "CREATE PROCEDURE dbo.r AS EXEC dbo.q WITH RESULT SETS ((k varchar(8) NOT NULL));");

        Assert.False(Field(doc, "k").Nullable);
        NoSet(doc, "k");
    }
}
