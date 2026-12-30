using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a write stores in a declared column of a temporary table or a table variable, observed and kept as tests: what haruspex's
/// stored facts rest on (Haruspex.SqlServer.Inference's README.md, "What a declared column stores"; decision 0155). Each runs in a
/// write session, alone in the test database and rolled back. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class StoredFactsObservationTests(SqlServerFixture server)
{
    private async Task<string> Run(string call, params string[] setup) => (await ObservedCall.Run(server, setup, call)).ToString();

    [Fact]
    public async Task Each_insert_stores_the_value_converted_to_the_declared_type()
    {
        // A string is padded to a fixed length, an int stored in a decimal takes its places, a datetime2 stored in a date keeps the
        // date; a string too long fails (2628) and a number outside the type fails (8115).
        // (The errors are caught, which leaves the test's own transaction open: neither dooms it.)
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @t TABLE (c char(4) NULL, n nchar(3) NULL, d decimal(5,2) NULL, dt date NULL);
            INSERT @t (c, n, d, dt) VALUES ('G', N'G', 7, CAST('2026-11-29T23:59:59.9999999' AS datetime2));
            SELECT '[' + t.c + ']' AS c, N'[' + t.n + N']' AS n, t.d, CONVERT(varchar(10), t.dt, 23) AS dt FROM @t AS t;
            DECLARE @v TABLE (v varchar(3) NULL);
            BEGIN TRY INSERT @v (v) VALUES ('abcdef'); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS long; END CATCH;
            BEGIN TRY INSERT @t (d) VALUES (12345); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS overflow; END CATCH;
            """;

        Assert.Equal("c,n,d,dt: [G   ],[G  ],7.00,2026-11-29 | long: 2628 | overflow: 8115", await Run(Call));
    }

    [Fact]
    public async Task A_number_stored_in_fewer_places_is_rounded_and_in_an_integer_truncated()
    {
        // Half away from zero into a decimal, and a carry that still fits is kept; toward zero into an integer.
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @t TABLE (k int NOT NULL, i int NULL, d decimal(5,2) NULL);
            INSERT @t (k, i, d) VALUES (1, 4.7, 4.565), (2, -4.7, -4.565), (3, 4.5, 99.995);
            SELECT t.i, t.d FROM @t AS t ORDER BY t.k;
            """;

        Assert.Equal("i,d: 4,4.57;-4,-4.57;4,100.00", await Run(Call));
    }

    [Fact]
    public async Task A_string_too_long_is_cut_short_under_ansi_warnings_off_and_a_number_outside_the_type_is_null_only_with_arithabort_off_too()
    {
        // ANSI_WARNINGS off cuts the string whatever ARITHABORT is; an overflow is NULL only with both off. A default too long is
        // cut the same.
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @t TABLE (k int NOT NULL, v varchar(3) NULL, d decimal(5,2) NULL, w varchar(2) NULL DEFAULT 'abcdef');
            SET ANSI_WARNINGS OFF; SET ARITHABORT ON;
            INSERT @t (k, v) VALUES (1, 'abcdef');
            SET ARITHABORT OFF;
            INSERT @t (k, d) VALUES (3, 12345);
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SELECT t.k, t.v, t.d, t.w FROM @t AS t ORDER BY t.k;
            """;

        Assert.Equal("k,v,d,w: 1,abc,null,ab;3,null,null,ab", await Run(Call));
        Assert.Equal(" ! 8115", await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT ON; DECLARE @t TABLE (d decimal(5,2) NULL); INSERT @t (d) VALUES (12345);"));
    }

    [Fact]
    public async Task A_value_a_check_lists_is_cut_short_in_a_shorter_column_under_ansi_warnings_off()
    {
        const string Call = """
            SET NOCOUNT ON; SET ANSI_WARNINGS OFF;
            DECLARE @o TABLE (kind nvarchar(20) NOT NULL CHECK (kind IN (N'retail', N'trade'))); INSERT @o (kind) VALUES (N'retail'), (N'trade');
            DECLARE @t TABLE (k nvarchar(3) NOT NULL); INSERT @t (k) SELECT o.kind FROM @o AS o;
            SELECT t.k FROM @t AS t ORDER BY t.k;
            """;

        Assert.Equal("k: ret;tra", await Run(Call));
    }

    [Fact]
    public async Task Insert_exec_fails_on_an_overflow_whatever_the_callers_options()
    {
        // Where INSERT … SELECT stores NULL under both options off, INSERT … EXEC fails (8114); a string is still cut short.
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @t TABLE (k char(4) NULL, n decimal(5,2) NULL);
            SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
            INSERT @t (k, n) EXEC dbo.obs_rows;
            INSERT @t (n) SELECT 12345;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SELECT '[' + t.k + ']' AS k, t.n FROM @t AS t ORDER BY t.k DESC;
            """;

        string[] setup = ["CREATE PROCEDURE dbo.obs_rows AS SELECT 'G' AS k, 7 AS n UNION ALL SELECT 'carriage', 123;", "CREATE PROCEDURE dbo.obs_big AS SELECT 12345 AS n;"];
        Assert.Equal("k,n: [G   ],7.00;[carr],123.00;null,null", await Run(Call, setup));
        Assert.Equal(" ! 8114", await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; DECLARE @t TABLE (n decimal(5,2) NULL); INSERT @t (n) EXEC dbo.obs_big;", setup));
    }

    [Fact]
    public async Task A_character_its_code_page_lacks_is_stored_as_another()
    {
        // Into varchar the character is converted to the column's code page; ASCII is the same in each, and nvarchar keeps all.
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @t TABLE (k int NOT NULL, g varchar(5) COLLATE Greek_CI_AS NULL, l varchar(5) COLLATE Latin1_General_CI_AS NULL, j varchar(5) COLLATE Japanese_CI_AS NULL, n nvarchar(5) NULL);
            INSERT @t VALUES (1, N'é', N'é', N'é', N'é'), (2, N'Ω', N'Ω', N'Ω', N'Ω'), (3, 'goods', 'goods', 'goods', 'goods');
            SELECT CONVERT(varchar(12), CAST(t.g AS varbinary(5)), 1) AS g, CONVERT(varchar(12), CAST(t.l AS varbinary(5)), 1) AS l, CONVERT(varchar(12), CAST(t.j AS varbinary(5)), 1) AS j, t.n FROM @t AS t ORDER BY t.k;
            """;

        Assert.Equal("g,l,j,n: 0x65,0xE9,0x65,é;0xD9,0x4F,0x83B6,Ω;0x676F6F6473,0x676F6F6473,0x676F6F6473,goods", await Run(Call));
    }

    [Fact]
    public async Task A_temporary_tables_varchar_and_nullable_char_lose_trailing_spaces_under_the_callers_ansi_padding_off()
    {
        // ANSI_PADDING is the caller's, not saved with the procedure; a table variable pads whatever it is, and so do NOT NULL char
        // and nchar.
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_pad AS
            SET NOCOUNT ON;
            DECLARE @v TABLE (c char(4) NULL, w varchar(5) NOT NULL);
            CREATE TABLE #t (c char(4) NULL, cn char(4) NOT NULL, w varchar(5) NOT NULL, n nchar(3) NULL);
            INSERT @v VALUES ('G', 'ab  ');
            INSERT #t VALUES ('G', 'G', 'ab  ', N'a');
            SELECT '[' + v.c + ']' AS c, '[' + v.w + ']' AS w FROM @v AS v;
            SELECT '[' + t.c + ']' AS c, '[' + t.cn + ']' AS cn, '[' + t.w + ']' AS w, N'[' + t.n + N']' AS n FROM #t AS t;
            """];

        Assert.Equal("c,w: [G   ],[ab  ] | c,cn,w,n: [G],[G   ],[ab],[a  ]", await Run("SET ANSI_PADDING OFF; EXEC dbo.obs_pad; SET ANSI_PADDING ON;", setup));
        Assert.Equal("c,w: [G   ],[ab  ] | c,cn,w,n: [G   ],[G   ],[ab  ],[a  ]", await Run("EXEC dbo.obs_pad;", setup));
    }

    /// <summary>
    /// Not only a temporary table: a CASE, a CHOOSE, an ISNULL, a set operation, a table variable and the table a function returns convert to a varchar too. char(5) is cut only
    /// where another char is beside it, and a national string or a max one never is.
    /// </summary>
    [Fact]
    public async Task A_conversion_to_varchar_cuts_trailing_spaces_under_the_callers_ansi_padding_off()
    {
        string[] setup = [
            "CREATE TABLE dbo.obs_cut (k int NOT NULL, c char(3) NOT NULL, n nchar(3) NOT NULL); INSERT dbo.obs_cut VALUES (1, 'ab', N'ab'), (2, '', N'');",
            "CREATE FUNCTION dbo.obs_cut_rows() RETURNS @r TABLE (k int NOT NULL, w varchar(9) NOT NULL) AS BEGIN INSERT @r SELECT t.k, t.c FROM dbo.obs_cut AS t; RETURN; END;",
            """
            CREATE PROCEDURE dbo.obs_cut_read AS
            SET NOCOUNT ON;
            DECLARE @v TABLE (k int NOT NULL, w varchar(9) NOT NULL, c char(5) NOT NULL, m varchar(max) NOT NULL, n nvarchar(9) NOT NULL);
            INSERT @v SELECT t.k, t.c, t.c, t.c, t.c FROM dbo.obs_cut AS t;
            SELECT DATALENGTH(CASE WHEN t.k < 9 THEN t.c ELSE 'none' END) AS w,
                DATALENGTH(ISNULL(CASE WHEN t.k > 9 THEN 'none' END, t.n)) AS wn,
                DATALENGTH(CASE WHEN t.k < 9 THEN 'ab ' ELSE 'none' END) AS lit,
                DATALENGTH(CASE WHEN t.k < 9 THEN t.c ELSE CAST('q' AS char(3)) END) AS same,
                DATALENGTH(CASE WHEN t.k < 9 THEN t.c ELSE CAST('q' AS char(5)) END) AS c5,
                DATALENGTH(ISNULL(CASE WHEN t.k > 9 THEN CAST('q' AS char(5)) END, 'ab')) AS c5v,
                DATALENGTH(CASE WHEN t.k < 9 THEN t.c ELSE N'none' END) AS n
            FROM dbo.obs_cut AS t ORDER BY t.k;
            SELECT DATALENGTH(v.w) AS w, DATALENGTH(v.c) AS c, DATALENGTH(v.m) AS m, DATALENGTH(v.n) AS n FROM @v AS v ORDER BY v.k;
            UPDATE v SET w = 'x' FROM @v AS v;
            UPDATE v SET w = t.c FROM @v AS v JOIN dbo.obs_cut AS t ON t.k = v.k;
            SELECT DATALENGTH(CHOOSE(t.k, t.c, t.c, 'none')) AS chosen, DATALENGTH(v.w) AS updated, DATALENGTH(f.w) AS returned
            FROM dbo.obs_cut AS t JOIN @v AS v ON v.k = t.k JOIN dbo.obs_cut_rows() AS f ON f.k = t.k ORDER BY t.k;
            SELECT DATALENGTH(u.w) AS united FROM (SELECT 1 AS k, 'ab ' AS w UNION ALL SELECT 2, 'none') AS u ORDER BY u.k;
            DECLARE @rows TABLE (k int NOT NULL, w varchar(3) NOT NULL, c char(3) NOT NULL, m varchar(max) NOT NULL, n nvarchar(9) NOT NULL);
            DECLARE @row TABLE (w varchar(3) NOT NULL, m varchar(max) NOT NULL, n nvarchar(9) NOT NULL);
            INSERT @rows VALUES (1, 'ab ', 'ab ', 'ab ', 'ab '), (2, 'q        ', 'q        ', 'q        ', 'q        ');
            INSERT @row VALUES ('ab ', 'ab ', 'ab ');
            SELECT DATALENGTH(r.w) AS w2, DATALENGTH(r.c) AS c2, DATALENGTH(r.m) AS m2, DATALENGTH(r.n) AS n2 FROM @rows AS r ORDER BY r.k;
            SELECT DATALENGTH(o.w) AS w1, DATALENGTH(o.m) AS m1, DATALENGTH(o.n) AS n1 FROM @row AS o;
            """];

        Assert.Equal("w,wn,lit,same,c5,c5v,n: 2,2,2,3,2,5,6;1,1,2,3,1,5,6 | w,c,m,n: 2,5,3,6;1,5,3,6 | chosen,updated,returned: 2,2,2;1,1,1 | united: 2;4 | w2,c2,m2,n2: 2,3,2,4;3,3,9,18 | w1,m1,n1: 3,3,6", await Run("SET ANSI_PADDING OFF; EXEC dbo.obs_cut_read; SET ANSI_PADDING ON;", setup));
        Assert.Equal("w,wn,lit,same,c5,c5v,n: 3,3,3,3,5,5,6;3,3,3,3,5,5,6 | w,c,m,n: 3,5,3,6;3,5,3,6 | chosen,updated,returned: 3,3,3;3,3,3 | united: 3;4 | w2,c2,m2,n2: 3,3,3,6;3,3,9,18 | w1,m1,n1: 3,3,6", await Run("EXEC dbo.obs_cut_read;", setup));
    }

    /// <summary>
    /// Two char(5) values in one expression: a column is cut where a computed char(5) comes before it, though no row takes that one, and not where the column comes first. A cut
    /// value stays cut in a CAST to its own type and in SELECT INTO, and is padded again where it is assigned; one that a column of a table created with the setting off holds stays cut in an ISNULL. A varchar, an nchar or a binary value beside one of its own type stays whole.
    /// </summary>
    [Fact]
    public async Task A_char_beside_a_computed_char_loses_its_trailing_spaces_under_the_callers_ansi_padding_off()
    {
        string[] setup = [
            "CREATE TABLE dbo.obs_same (k int NOT NULL, p char(5) NOT NULL, p2 char(5) NOT NULL, w varchar(3) NOT NULL, n nchar(5) NOT NULL, b binary(3) NOT NULL); INSERT dbo.obs_same VALUES (1, 'a', 'b', 'a  ', N'a', 0x01), (5, 'a', 'b', 'a  ', N'a', 0x01);",
            "SET ANSI_PADDING OFF; EXEC ('CREATE TABLE dbo.obs_held (c char(4) NULL); INSERT dbo.obs_held VALUES (''ab'');'); SET ANSI_PADDING ON;",
            """
            CREATE PROCEDURE dbo.obs_same_read AS
            SET NOCOUNT ON;
            DECLARE @v char(5);
            SELECT DATALENGTH(CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) ELSE t.p END) AS computed_first,
                DATALENGTH(CASE WHEN t.k < 3 THEN t.p ELSE CAST('q' AS char(5)) END) AS column_first,
                DATALENGTH(CASE WHEN t.k < 3 THEN t.p ELSE t.p2 END) AS columns,
                DATALENGTH(CASE WHEN 1 = 0 THEN CAST('q' AS char(5)) ELSE t.p END) AS never_taken,
                DATALENGTH(COALESCE(CAST(NULL AS char(5)), t.p)) AS typed_null,
                DATALENGTH(CASE WHEN t.k < 3 THEN NULL ELSE t.p END) AS bare_null,
                DATALENGTH(ISNULL(CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) END, t.p)) AS filled,
                DATALENGTH(ISNULL(CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) END, t.w)) AS filled_varchar
            FROM dbo.obs_same AS t ORDER BY t.k;
            SELECT DATALENGTH(GREATEST(CAST('0' AS char(5)), t.p)) AS g, DATALENGTH(LEAST(CAST('z' AS char(5)), t.p)) AS l, DATALENGTH(GREATEST(t.p, CAST('0' AS char(5)))) AS g2
            FROM dbo.obs_same AS t WHERE t.k = 5;
            SELECT DATALENGTH(CASE WHEN t.k < 3 THEN 'q  ' ELSE t.w END) AS w, DATALENGTH(CASE WHEN t.k < 3 THEN CAST(N'q' AS nchar(5)) ELSE t.n END) AS n,
                DATALENGTH(CASE WHEN t.k < 3 THEN CAST(0x02 AS binary(3)) ELSE t.b END) AS b, DATALENGTH(CAST(CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) ELSE t.p END AS char(5))) AS again
            FROM dbo.obs_same AS t WHERE t.k = 5;
            SELECT CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) ELSE t.p END AS c INTO #i FROM dbo.obs_same AS t WHERE t.k = 5;
            SELECT @v = CASE WHEN t.k < 3 THEN CAST('q' AS char(5)) ELSE t.p END FROM dbo.obs_same AS t WHERE t.k = 5;
            SELECT DATALENGTH(i.c) AS selected_into, DATALENGTH(@v) AS assigned, (SELECT DATALENGTH(ISNULL(o.c, '----')) FROM dbo.obs_held AS o) AS held FROM #i AS i;
            """];

        const string names = "computed_first,column_first,columns,never_taken,typed_null,bare_null,filled,filled_varchar";
        Assert.Equal($"{names}: 5,5,5,1,1,null,5,5;1,5,5,1,1,5,1,5 | g,l,g2: 1,1,5 | w,n,b,again: 3,10,3,1 | selected_into,assigned,held: 1,5,2", await Run("SET ANSI_PADDING OFF; EXEC dbo.obs_same_read; SET ANSI_PADDING ON;", setup));
        Assert.Equal($"{names}: 5,5,5,5,5,null,5,5;5,5,5,5,5,5,5,5 | g,l,g2: 5,5,5 | w,n,b,again: 3,10,3,5 | selected_into,assigned,held: 5,5,2", await Run("EXEC dbo.obs_same_read;", setup));
    }

    [Fact]
    public async Task A_temporary_table_keeps_one_space_of_a_value_of_spaces_alone_under_the_callers_ansi_padding_off()
    {
        // Never an empty string: '' in a nullable char is padded and then cut to one space. varchar(max) and the national types keep all.
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_blank AS
            SET NOCOUNT ON;
            CREATE TABLE #t (k int NOT NULL, w varchar(5) NULL, u varchar(5) COLLATE Latin1_General_100_BIN2_UTF8 NULL, m varchar(max) NULL, c char(3) NULL, n nvarchar(5) NULL);
            INSERT #t VALUES (1, '', '', '', '', N''), (2, '   ', '   ', '   ', '   ', N'   ');
            SELECT '[' + t.w + ']' AS w, '[' + t.u + ']' AS u, '[' + t.m + ']' AS m, '[' + t.c + ']' AS c, N'[' + t.n + N']' AS n FROM #t AS t ORDER BY t.k;
            """];

        Assert.Equal("w,u,m,c,n: [],[],[],[ ],[];[ ],[ ],[   ],[ ],[   ]", await Run("SET ANSI_PADDING OFF; EXEC dbo.obs_blank; SET ANSI_PADDING ON;", setup));
        Assert.Equal("w,u,m,c,n: [],[],[],[   ],[];[   ],[   ],[   ],[   ],[   ]", await Run("EXEC dbo.obs_blank;", setup));
    }

    [Fact]
    public async Task An_omitted_column_stores_its_default_or_null()
    {
        // A literal default, an expression default, NULL without one, the next identity value; a computed column is computed.
        const string Call = """
            SET NOCOUNT ON;
            CREATE TABLE #o (id int IDENTITY(5, 1), a varchar(10) NULL DEFAULT 'dflt', b varchar(10) NULL, c datetime2 NOT NULL DEFAULT SYSDATETIME(), e AS (id * 2));
            INSERT #o (b) VALUES ('bb');
            INSERT #o DEFAULT VALUES;
            SELECT o.id, o.a, o.b, IIF(o.c IS NULL, 'null', 'set') AS c, o.e FROM #o AS o ORDER BY o.id;
            """;

        Assert.Equal("id,a,b,c,e: 5,dflt,bb,set,10;6,dflt,null,set,12", await Run(Call));
    }

    [Fact]
    public async Task A_rollback_keeps_a_table_variables_rows_and_undoes_a_temporary_tables()
    {
        // Rolled back to a SAVE TRANSACTION, as the test's own transaction must stay open: a table variable takes no part in it.
        const string Call = """
            SET NOCOUNT ON;
            DECLARE @v TABLE (a int); CREATE TABLE #r (a int);
            SAVE TRANSACTION obs; INSERT @v VALUES (1); INSERT #r VALUES (1); ROLLBACK TRANSACTION obs;
            SELECT (SELECT COUNT(*) FROM @v) AS v, (SELECT COUNT(*) FROM #r) AS r;
            """;

        Assert.Equal("v,r: 1,0", await Run(Call));
    }

    [Fact]
    public async Task A_temporary_table_has_no_trigger_and_a_table_variable_is_neither_truncated_nor_altered()
    {
        // So no write to either changes what a column holds behind the walk's back.
        const string Call = """
            SET NOCOUNT ON;
            CREATE TABLE #x (a int);
            BEGIN TRY EXEC ('CREATE TRIGGER obs_tr ON #x AFTER INSERT AS SELECT 1;'); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS trigger_on_temp; END CATCH;
            BEGIN TRY EXEC ('DECLARE @w TABLE (a int); TRUNCATE TABLE @w;'); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS truncate_variable; END CATCH;
            BEGIN TRY EXEC ('DECLARE @w TABLE (a int); ALTER TABLE @w ADD b int;'); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS alter_variable; END CATCH;
            """;

        Assert.Equal("trigger_on_temp: 167 | truncate_variable: 102 | alter_variable: 102", await Run(Call));
    }

    /// <summary>The rows go whole, whatever was in the table before, which must be empty (4905). Partition 1 is the whole of a table that isn't partitioned.</summary>
    [Theory]
    [InlineData("ALTER TABLE #a SWITCH TO #t;")]
    [InlineData("ALTER TABLE #a SWITCH PARTITION 1 TO #t PARTITION 1;")]
    [InlineData("ALTER TABLE #a SWITCH TO #t WITH (WAIT_AT_LOW_PRIORITY (MAX_DURATION = 0 MINUTES, ABORT_AFTER_WAIT = NONE));")]
    [InlineData("ALTER TABLE tempdb..#a SWITCH TO tempdb.dbo.[#T];")]
    [InlineData("EXEC dbo.switches;")]
    [InlineData("INSERT dbo.fires VALUES (1);")]
    public async Task A_switch_moves_every_row_of_one_temporary_table_into_another(string moves)
    {
        string[] setup =
        [
            "CREATE PROCEDURE dbo.switches AS ALTER TABLE #a SWITCH TO #t;",
            "CREATE TABLE dbo.fires (n int NOT NULL);",
            "CREATE TRIGGER dbo.fired ON dbo.fires AFTER INSERT AS SET NOCOUNT ON; ALTER TABLE #a SWITCH TO #t;",
        ];

        Assert.Equal("n: null;2 | n: ", await Run(
            $"{Switched} INSERT #t VALUES (1); DELETE #t; {moves} SELECT t.n FROM #t AS t ORDER BY t.n; SELECT a.n FROM #a AS a;", setup));
    }

    private const string Switched = "SET NOCOUNT ON; CREATE TABLE #t (n int NULL); CREATE TABLE #a (n int NULL); INSERT #a VALUES (NULL), (2);";

    /// <summary>So the only temporary table a <c>SWITCH</c> fills is the one it names: not itself (4955), one that has a row (4905) or one that a synonym stands for (1088, 4909). Nor does one move rows between a temporary table and a permanent one (1088, 608).</summary>
    [Theory]
    [InlineData("ALTER TABLE #a SWITCH TO #a;", 4955)]
    [InlineData("INSERT #t VALUES (1); ALTER TABLE #a SWITCH TO #t;", 4905)]
    [InlineData("ALTER TABLE #a SWITCH TO dbo.other;", 1088)]
    [InlineData("ALTER TABLE dbo.one SWITCH TO #t;", 4909)]
    [InlineData("ALTER TABLE #a SWITCH TO dbo.stored;", 1088)]
    [InlineData("ALTER TABLE dbo.stored SWITCH TO #t;", 608)]
    public async Task A_switch_to_the_same_table_to_one_with_rows_through_a_synonym_or_to_or_from_a_permanent_table_fails(string moves, int error)
    {
        string[] setup = ["CREATE SYNONYM dbo.one FOR tempdb..#a;", "CREATE SYNONYM dbo.other FOR tempdb..#t;", "CREATE TABLE dbo.stored (n int NULL);"];

        Assert.Equal($" ! {error}", await Run($"{Switched} {moves}", setup));
    }

    // ---- what haruspex infers, checked against what the procedures return ----------------------------------------------------

    private const string Orders = """
        CREATE TABLE dbo.obs_order (id int NOT NULL PRIMARY KEY, status varchar(10) COLLATE Latin1_General_BIN2 NOT NULL, total decimal(9,2) NOT NULL, note nvarchar(20) NULL);
        CREATE TABLE dbo.obs_ranged (n int NOT NULL CHECK (n BETWEEN 10 AND 20));
        INSERT INTO dbo.obs_order (id, status, total, note) VALUES (1, 'open', 12.50, NULL), (2, 'shut', 3.00, N'n'), (3, 'held', 7.25, N'x');
        INSERT INTO dbo.obs_ranged (n) VALUES (10), (20);
        """;

    /// <summary>The procedures whose claims are checked against what they return: each path a declared table's facts take.</summary>
    private static readonly string[] Procedures =
    [
        // Converted on the way in: padded, rounded, truncated; a column left out takes its default or NULL; an identity its next value.
        """
        CREATE PROCEDURE dbo.obs_stored AS
        DECLARE @t TABLE (id int IDENTITY(1, 1) NOT NULL, kind varchar(20) NULL, code char(4) NULL, d decimal(5,2) NULL, i int NULL, dflt varchar(8) NULL DEFAULT 'dflt', b nvarchar(5) NULL);
        INSERT @t (kind, code, d, i) SELECT 'goods', 'G', 4.565, 4.7 FROM dbo.obs_order AS o;
        INSERT @t (kind, d, i, b) VALUES ('carriage', 7, -4.7, N'é');
        SELECT t.id, t.kind, t.code, t.d, t.i, t.dflt, t.b FROM @t AS t;
        """,
        // A temporary table: its varchar and nullable char may lose trailing spaces under the caller's ANSI_PADDING off, so each
        // item is claimed with and without them (decision 0229).
        """
        CREATE PROCEDURE dbo.obs_temp AS
        CREATE TABLE #t (kind varchar(20) NOT NULL, code char(4) NULL, fixed char(4) NOT NULL);
        INSERT #t (kind, code, fixed) VALUES ('goods ', 'G', 'F');
        INSERT #t (kind, fixed) SELECT o.status, 'F' FROM dbo.obs_order AS o WHERE o.status IN ('open', 'shut');
        SELECT t.kind, t.code, t.fixed FROM #t AS t;
        """,
        // Two paths, a loop, an update after.
        """
        CREATE PROCEDURE dbo.obs_paths AS
        DECLARE @a TABLE (k varchar(5) NULL); DECLARE @b TABLE (k varchar(5) NULL); DECLARE @i int = 0;
        IF EXISTS (SELECT 1 FROM dbo.obs_order AS o WHERE o.id = 1) INSERT @a (k) VALUES ('a'); ELSE INSERT @a (k) VALUES ('z');
        WHILE @i < 3 BEGIN INSERT @b (k) SELECT x.k FROM @a AS x; INSERT @a (k) VALUES ('b'); SET @i += 1; END;
        UPDATE @b SET k = 'c' WHERE k = 'b';
        UPDATE @b SET k = NULL WHERE k = 'a';
        SELECT b.k FROM @b AS b;
        """,
        // A callee writes the caller's temporary table; INSERT … EXEC stores a callee's columns converted.
        "CREATE PROCEDURE dbo.obs_callee AS INSERT #c (k) VALUES ('callee');",
        "CREATE PROCEDURE dbo.obs_rowset AS SELECT IIF(o.id = 1, 'G', 'carriage') AS k, IIF(o.id = 1, 7, 123) AS n FROM dbo.obs_order AS o;",
        """
        CREATE PROCEDURE dbo.obs_calls AS
        CREATE TABLE #c (k varchar(8) NULL);
        INSERT #c (k) VALUES ('caller');
        EXEC dbo.obs_callee;
        DECLARE @x TABLE (k char(10) NOT NULL, n decimal(5,2) NULL);
        INSERT @x (k, n) EXEC dbo.obs_rowset;
        SELECT c.k, x.k AS xk, x.n FROM #c AS c CROSS JOIN @x AS x;
        """,
        // A number in a column whose CHECK gives a range, by each kind of write, beside numbers whose range is another.
        "CREATE PROCEDURE dbo.obs_zero AS SELECT 0 AS c;",
        """
        CREATE PROCEDURE dbo.obs_checked AS
        CREATE TABLE #v (c int NOT NULL CHECK (c >= 0)); CREATE TABLE #u (c decimal(5,2) NOT NULL CHECK (c >= 0));
        CREATE TABLE #e (c int NOT NULL CHECK (c >= 0)); CREATE TABLE #d (c int NOT NULL DEFAULT 0 CHECK (c >= 0), o int NULL);
        INSERT #v (c) VALUES (0); INSERT #v (c) SELECT r.n FROM dbo.obs_ranged AS r;
        INSERT #u (c) SELECT r.n FROM dbo.obs_ranged AS r; UPDATE #u SET c = 0 WHERE c = 10;
        INSERT #e (c) EXEC dbo.obs_zero; INSERT #e (c) SELECT r.n FROM dbo.obs_ranged AS r;
        INSERT #d (o) VALUES (1); INSERT #d (c) SELECT r.n FROM dbo.obs_ranged AS r;
        SELECT v.c AS v, u.c AS u, e.c AS e, d.c AS d FROM #v AS v CROSS JOIN #u AS u CROSS JOIN #e AS e CROSS JOIN #d AS d;
        """,
        // Once the CHECK is off, a number outside it is stored beside those stored before.
        """
        CREATE PROCEDURE dbo.obs_unchecked AS
        CREATE TABLE #t (c int NOT NULL CHECK (c BETWEEN 1 AND 5));
        INSERT #t (c) VALUES (1); ALTER TABLE #t NOCHECK CONSTRAINT ALL; INSERT #t (c) VALUES (99);
        SELECT t.c FROM #t AS t;
        """,
        // A table variable keeps its rows through a rollback.
        """
        CREATE PROCEDURE dbo.obs_rollback AS
        DECLARE @t TABLE (k varchar(5) NULL);
        SAVE TRANSACTION obs_s; INSERT @t (k) VALUES ('a'); ROLLBACK TRANSACTION obs_s;
        SELECT t.k FROM @t AS t;
        """,
    ];

    private static string Name(string procedure) => procedure.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries)[2];

    private static IrDocument Infer(string name) =>
        InferProcedure.Infer(name, [("o.sql", Orders.Split("INSERT", 2)[0]), .. Procedures.Select((p, i) => ($"p{i}.sql", p))]);

    [Fact]
    public async Task What_haruspex_infers_a_declared_table_holds_holds_for_what_it_returns()
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        foreach (var batch in (string[])[Orders, .. Procedures])
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        foreach (var name in Procedures.Select(Name).Where(n => n is not ("dbo.obs_callee" or "dbo.obs_rowset" or "dbo.obs_zero")))
        {
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, "none", name, new Dictionary<string, RunArgument>()));
            var ir = Infer(name);

            Assert.Empty(ir.Unknowns);
            Assert.True(observed.Sum(r => r.Rows.Count) > 0, $"{name} returned no row, so checks nothing.");
            Assert.Empty(IrValidator.Validate(ir, name, observed).Violations);
        }
    }

    [Fact]
    public void What_is_checked_against_the_server_claims_what_was_stored()
    {
        // The claims the run above checks, so that one quietly dropped would be seen.
        static IrField Field(IrDocument doc, string field) => Assert.Single(Assert.Single(doc.Types.Values).Fields, f => f.Name == field);
        static string[] Items(IrDocument doc, string field) =>
            [.. (Assert.IsType<IrScalar>(Field(doc, field).Type).Facets?.Values?.Items ?? []).Select(i => i.Text).Order(StringComparer.Ordinal)];

        var stored = Infer("dbo.obs_stored");
        Assert.Equal(["carriage", "goods"], Items(stored, "kind"));
        Assert.False(Field(stored, "kind").Nullable);
        Assert.Equal(["G   "], Items(stored, "code"));
        Assert.Equal(["4.57", "7"], Items(stored, "d"));
        Assert.Equal(["-4", "4"], Items(stored, "i"));
        Assert.Equal(["dflt"], Items(stored, "dflt"));
        Assert.False(Field(stored, "dflt").Nullable);
        Assert.Equal(["é"], Items(stored, "b"));
        Assert.False(Field(stored, "id").Nullable);

        var temp = Infer("dbo.obs_temp");
        Assert.Equal(["goods", "open", "shut"], Items(temp, "kind"));
        Assert.Equal(["G", "G   "], Items(temp, "code"));
        Assert.Equal(["F   "], Items(temp, "fixed"));

        var paths = Infer("dbo.obs_paths");
        Assert.Equal(["a", "b", "c", "z"], Items(paths, "k"));
        Assert.True(Field(paths, "k").Nullable);

        var calls = Infer("dbo.obs_calls");
        Assert.Equal(["callee", "caller"], Items(calls, "k"));
        Assert.Equal(["G         ", "carriage  "], Items(calls, "xk"));
        Assert.Equal(["123", "7"], Items(calls, "n"));

        var ranged = Infer("dbo.obs_checked");
        Assert.All((string[])["v", "u", "e", "d"], name => Assert.Equal("0", Assert.IsType<IrScalar>(Field(ranged, name).Type).Facets!.Min!.Value));
        Assert.Equal(["1", "99"], Items(Infer("dbo.obs_unchecked"), "c"));

        Assert.Equal(["a"], Items(Infer("dbo.obs_rollback"), "k"));
    }
}
