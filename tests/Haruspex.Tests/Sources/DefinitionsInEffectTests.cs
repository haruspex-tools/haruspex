using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// Which definition of a procedure, function or view the model keeps (<c>DefinitionsInEffect</c>, after <c>ScriptDefinitions</c>
/// has read each script in batch order): within one script the last stands, as it does when the script runs; across scripts,
/// whose order a folder doesn't give, a second definition stays a doubt
/// (<c>docs/decisions/0080-the-last-definition-in-a-script-stands.md</c>). Observed in <c>ExecObservationTests.Definitions.cs</c>.
/// </summary>
public class DefinitionsInEffectTests
{
    private static readonly ObjectName ArchiveOrders = new("shop", "archive_orders");

    private const string Stub = "create procedure shop.archive_orders as return 0;";

    private const string Altered = "alter procedure shop.archive_orders @before date as select o.order_id from shop.customer_order as o where o.placed_on < @before;";

    private static SchemaReadResult Read(params (string File, string Text)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (file, text) in files)
            dir.File(file, text);
        return SqlScriptFolder.Read(dir.Path);
    }

    private static SchemaReadResult ReadUnder(string? collation, string script)
    {
        using var dir = new TempDirectory();
        dir.File("item.sql", script);
        return SqlScriptFolder.Read(dir.Path, collation: collation, catalogCollation: collation is null ? null : CatalogCollations.DatabaseDefault);
    }

    private static Procedure Archive(SchemaReadResult read) => read.Model.FindProcedure(ArchiveOrders) ?? throw new InvalidOperationException("No shop.archive_orders.");

    [Fact]
    public void A_stub_created_and_then_altered_in_one_script_is_its_alter()
    {
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\n{Altered}"));

        var archive = Archive(read);
        Assert.Empty(read.Diagnostics);
        Assert.Null(archive.Redefinition);
        Assert.Equal(3, archive.Span.Start.Line);
        Assert.Equal("@before", Assert.Single(archive.Parameters).Name);
    }

    [Theory]
    [InlineData("drop procedure shop.archive_orders;")]
    [InlineData("drop procedure if exists shop.archive_orders;")]
    [InlineData("if object_id(N'shop.archive_orders') is not null drop procedure shop.archive_orders;")]
    [InlineData("if object_id('shop.archive_orders', 'P') is not null begin drop procedure shop.archive_orders; end")]
    public void A_procedure_dropped_and_created_again_in_one_script_is_its_last_create(string drop)
    {
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\n{drop}\nGO\n{Altered.Replace("alter", "create", StringComparison.Ordinal)}"));

        var archive = Archive(read);
        Assert.Empty(read.Diagnostics);
        Assert.Null(archive.Redefinition);
        Assert.Equal(5, archive.Span.Start.Line);
    }

    [Fact]
    public void A_drop_under_a_condition_that_may_be_false_leaves_which_definition_stands_in_doubt()
    {
        // If the condition is false, the second CREATE fails (2714) and the first stands; if true, the second does.
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\nif @@servername = N'x' drop procedure shop.archive_orders;\nGO\n{Altered.Replace("alter", "create", StringComparison.Ordinal)}"));

        Assert.Equal(RedefiningStatement.DropProcedure, Archive(read).Redefinition?.Statement);
    }

    [Theory]
    [InlineData("if object_id(N'shop.archive_orders', N'V') is not null drop procedure shop.archive_orders;")]
    [InlineData("if object_id(N'shop.archive_orders', N'PC') is not null drop procedure shop.archive_orders;")]
    public void A_drop_under_an_object_id_test_that_may_not_find_the_object_dropped_is_a_doubt(string drop)
    {
        // OBJECT_ID with a type finds only an object of that type: a view's V, a CLR procedure's PC, not a procedure's P.
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\n{drop}\nGO\n{Altered.Replace("alter", "create", StringComparison.Ordinal)}"));

        Assert.Equal(RedefiningStatement.DropProcedure, Archive(read).Redefinition?.Statement);
    }

    [Theory]
    [InlineData("if object_id(N'archive_orders') is not null drop procedure dbo.archive_orders;")]
    [InlineData("if object_id(N'dbo.archive_orders') is not null drop procedure archive_orders;")]
    public void A_drop_whose_guard_names_its_object_with_a_schema_only_on_one_side_is_a_doubt(string drop)
    {
        // An unqualified name means the caller's default schema, which needn't be dbo: the guard may test another object.
        var read = Read(("archive_orders.sql", $"create procedure dbo.archive_orders as return 0;\nGO\n{drop}\nGO\ncreate procedure dbo.archive_orders @before date as select @before as before;"));

        var archive = read.Model.FindProcedure(new ObjectName("dbo", "archive_orders"))!;
        Assert.Equal(RedefiningStatement.DropProcedure, archive.Redefinition?.Statement);
    }

    [Fact]
    public void A_function_dropped_under_an_object_id_test_of_another_kind_is_a_doubt_and_of_its_own_kind_is_not()
    {
        // OBJECT_ID(…, N'FN') is null for an inline function, so the drop doesn't run and the second CREATE is refused (2714).
        static Function Total(string type) => Assert.Single(Read(("order_total.sql", $"""
            create function shop.order_total() returns table as return select 1 as a;
            GO
            if object_id(N'shop.order_total', N'{type}') is not null drop function shop.order_total;
            GO
            create function shop.order_total() returns table as return select 'x' as b;
            """)).Model.Functions);

        Assert.Equal(RedefiningStatement.DropFunction, Total("FN").Redefinition?.Statement);
        Assert.Null(Total("IF").Redefinition);
        Assert.Equal(5, Total("IF").Span.Start.Line);
    }

    [Fact]
    public void Create_or_alter_twice_in_one_script_is_its_second()
    {
        var read = Read(("archive_orders.sql", $"create or alter procedure shop.archive_orders as return 0;\nGO\n{Altered.Replace("alter", "create or alter", StringComparison.Ordinal)}"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal("@before", Assert.Single(Archive(read).Parameters).Name);
    }

    [Fact]
    public void A_second_create_in_one_script_is_refused_by_the_server_so_the_first_stands_and_is_reported()
    {
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\n{Altered.Replace("alter", "create", StringComparison.Ordinal)}"));

        Assert.Equal(SourceCodes.DefinedTwice, Assert.Single(read.Diagnostics).Code);
        Assert.Empty(Archive(read).Parameters);
    }

    [Fact]
    public void A_procedure_created_and_then_dropped_in_one_script_is_not_in_the_model()
    {
        var read = Read(("archive_orders.sql", $"{Stub}\nGO\ndrop procedure shop.archive_orders;"));

        Assert.Null(read.Model.FindProcedure(ArchiveOrders));
    }

    [Fact]
    public void A_procedure_only_altered_whose_stub_is_dynamic_sql_is_its_alter()
    {
        // The stub is made by code that would have to run, so only the ALTER is seen; whatever stood before, the ALTER replaces
        // it whole, and nothing else in the project changes it after.
        var read = Read(("archive_orders.sql", $"if object_id(N'shop.archive_orders') is null exec sp_executesql N'{Stub}';\nGO\n{Altered}"));

        var archive = Archive(read);
        Assert.Empty(read.Diagnostics);
        Assert.Null(archive.Redefinition);
        Assert.Equal("@before", Assert.Single(archive.Parameters).Name);
    }

    [Theory]
    [InlineData("a.sql", Stub, "b.sql", Altered)]
    [InlineData("a.sql", Altered, "b.sql", Altered)]
    [InlineData("a.sql", Altered, "b.sql", "drop procedure shop.archive_orders;")]
    [InlineData("a.sql", Stub, "b.sql", "drop procedure if exists shop.archive_orders;\nGO\n" + Stub)]
    public void Definitions_in_two_scripts_whose_order_a_folder_does_not_give_stay_a_doubt(string first, string one, string second, string other)
    {
        var read = Read((first, one), (second, other));

        Assert.True(Archive(read).Redefinition is not null || read.Diagnostics.Any(d => d.Code == SourceCodes.DefinedTwice));
    }

    [Fact]
    public void A_stub_created_in_one_script_and_altered_in_another_is_a_doubt_as_before()
    {
        var read = Read(("a.sql", Stub), ("b.sql", Altered));

        Assert.Equal(RedefiningStatement.AlterProcedure, Archive(read).Redefinition?.Statement);
    }

    [Fact]
    public void The_definition_that_stands_keeps_the_ansi_nulls_setting_in_force_where_it_is()
    {
        // An ALTER takes the setting in force when it runs, not the stub's (observed: An_alter_keeps_the_ansi_nulls_setting_in_force_when_it_runs).
        var read = Read(("archive_orders.sql", $"set ansi_nulls off;\nGO\n{Stub}\nGO\nset ansi_nulls on;\nGO\n{Altered}"));

        Assert.False(Archive(read).AnsiNullsOff);
        Assert.True(Archive(Read(("archive_orders.sql", $"{Stub}\nGO\nset ansi_nulls off;\nGO\n{Altered}"))).AnsiNullsOff);
    }

    [Fact]
    public void A_function_and_a_view_follow_the_same_rule()
    {
        var read = Read(("objects.sql", """
            create function shop.order_total(@order_id int) returns int as begin return 0; end
            GO
            alter function shop.order_total(@order_id int) returns decimal(9,2) as begin return 1.5; end
            GO
            create view shop.open_orders as select 1 as stub;
            GO
            drop view if exists shop.open_orders;
            GO
            create view shop.open_orders as select 1 as order_id;
            GO
            """));

        Assert.Empty(read.Diagnostics);
        var total = Assert.Single(read.Model.Functions);
        Assert.Null(total.Redefinition);
        Assert.Equal(3, total.Span.Start.Line);
        var view = Assert.Single(read.Model.Views);
        Assert.Null(view.Redefinition);
        Assert.Equal(9, view.Span.Start.Line);
    }

    [Theory]
    [InlineData("alter")]
    [InlineData("create or alter")]
    public void A_function_altered_to_another_kind_is_refused_so_the_earlier_definition_stands(string change)
    {
        // A function's kind can't change in place (2010, observed: A_function_s_kind_cannot_change_by_alter).
        var read = Read(("order_total.sql", $"""
            create function shop.order_total(@order_id int) returns int as begin return 0; end
            GO
            {change} function shop.order_total(@order_id int) returns table as return select 1 as total;
            """));

        var total = Assert.Single(read.Model.Functions);
        Assert.IsType<ScalarFunction>(total);
        Assert.Null(total.Redefinition);
        Assert.Equal(1, total.Span.Start.Line);
    }

    [Fact]
    public void A_function_only_altered_is_a_doubt_since_the_kind_of_what_it_alters_is_unseen()
    {
        // Unlike a procedure's, a function's ALTER may be refused by what stood before it: a stub of another kind (2010).
        var read = Read(("order_total.sql", "if object_id(N'shop.order_total') is null exec sp_executesql N'create function shop.order_total() returns int as begin return 0; end';\nGO\nalter function shop.order_total() returns table as return select 1 as total;"));

        Assert.Equal(RedefiningStatement.AlterFunction, Assert.Single(read.Model.Functions).Redefinition?.Statement);
    }

    [Fact]
    public void A_view_created_and_altered_in_one_script_is_its_alter_and_in_two_scripts_a_doubt()
    {
        var one = Read(("v.sql", "create view shop.open_orders as select 1 as stub;\nGO\nalter view shop.open_orders as select 1 as order_id;"));
        var two = Read(("a.sql", "create view shop.open_orders as select 1 as stub;"), ("b.sql", "alter view shop.open_orders as select 1 as order_id;"));

        Assert.Null(Assert.Single(one.Model.Views).Redefinition);
        Assert.Equal(3, Assert.Single(one.Model.Views).Span.Start.Line);
        Assert.Equal(RedefiningStatement.AlterView, Assert.Single(two.Model.Views).Redefinition?.Statement);
    }

    // ---- synonyms ---------------------------------------------------------------------------------------------------------

    private const string SmallBins = "create synonym shop.bin for shop.bin_small;";

    private const string LargeBins = "create synonym shop.bin for shop.bin_large;";

    private static string Target(SchemaReadResult read) => Assert.Single(read.Model.Synonyms).For.Text;

    [Theory]
    [InlineData("drop synonym shop.bin;")]
    [InlineData("drop synonym if exists shop.bin;")]
    [InlineData("if object_id(N'shop.bin') is not null drop synonym shop.bin;")]
    [InlineData("if object_id('shop.bin', 'SN') is not null begin drop synonym shop.bin; end")]
    public void A_synonym_dropped_and_created_again_in_one_script_stands_for_its_last_target(string drop)
    {
        // Observed: A_synonym_dropped_and_created_again_stands_for_its_last_target.
        var read = Read(("bin.sql", $"{SmallBins}\nGO\n{drop}\nGO\n{LargeBins}"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal("shop.bin_large", Target(read));
        Assert.Equal(5, Assert.Single(read.Model.Synonyms).Span.Start.Line);
    }

    [Theory]
    [InlineData("if @@servername = N'x' drop synonym shop.bin;", 3)]
    [InlineData("if object_id(N'shop.bin', N'U') is not null drop synonym shop.bin;", 3)]
    [InlineData("", 5)]
    public void A_synonym_created_again_after_a_drop_that_may_not_run_is_defined_twice(string drop, int line)
    {
        // If the drop doesn't run, the second CREATE is refused (2714) and the first target stands; if it does, the second. A
        // synonym has no record of a doubt, so the read stops with the definition twice rather than pick one: reported at the drop
        // that may not run, or with none at the second CREATE.
        var read = Read(("bin.sql", $"{SmallBins}\nGO\n{drop}\nGO\n{LargeBins}"));

        var twice = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.DefinedTwice, twice.Code);
        Assert.Equal(line, Assert.IsType<SourceLocation>(twice.At).Line);
    }

    [Theory]
    [InlineData("")]
    [InlineData("drop synonym shop.bin;\nGO\n")]
    public void A_synonym_created_in_two_scripts_is_defined_twice(string drop)
    {
        // Which runs last a folder doesn't say, so which target stands isn't known, with a drop before the second or without.
        var read = Read(("a.sql", SmallBins), ("b.sql", drop + LargeBins));

        Assert.Equal(SourceCodes.DefinedTwice, Assert.Single(read.Diagnostics).Code);
    }

    [Fact]
    public void A_synonym_dropped_in_another_script_keeps_its_target()
    {
        // Whichever runs first, a reference through it reads its one target or fails because there is none: it never reads another.
        var read = Read(("a.sql", SmallBins), ("b.sql", "drop synonym shop.bin;"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal("shop.bin_small", Target(read));
    }

    [Fact]
    public void A_synonym_created_and_then_dropped_in_one_script_is_not_in_the_model()
    {
        var read = Read(("bin.sql", $"{SmallBins}\nGO\ndrop synonym shop.bin;"));

        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.Model.Synonyms);
    }

    [Theory]
    [InlineData("if @@servername = N'x' begin drop synonym shop.bin; create synonym shop.bin for shop.bin_large; end")]
    [InlineData("create procedure shop.move_bins as drop synonym shop.bin; create synonym shop.bin for shop.bin_large;")]
    [InlineData("begin try create synonym shop.bin for shop.bin_large; end try begin catch select 1 as failed; end catch")]
    public void A_synonym_a_statement_that_may_run_creates_for_another_target_is_defined_twice(string move)
    {
        // Observed: A_synonym_created_in_a_body_stands_for_the_body_s_target. Which target stands isn't known, and a synonym has no
        // record of a doubt, so the read stops, as for a CREATE after a drop that may not run, and the synonym is left out.
        var read = Read(("bin.sql", $"{SmallBins}\nGO\n{move}"));

        var twice = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.DefinedTwice, twice.Code);
        Assert.Equal(3, Assert.IsType<SourceLocation>(twice.At).Line);
        Assert.Empty(read.Model.Synonyms);
    }

    [Theory]
    [InlineData("if @@servername = N'x' begin drop synonym shop.bin; create synonym shop.bin for shop.BIN_SMALL; end")]
    [InlineData("if object_id(N'shop.bin') is null create synonym shop.bin for shop.bin_small;")]
    public void A_synonym_a_statement_that_may_run_creates_for_the_same_target_keeps_it(string again)
    {
        var read = Read(("bin.sql", $"{SmallBins}\nGO\n{again}"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal("shop.bin_small", Target(read));
        Assert.Equal(1, Assert.Single(read.Model.Synonyms).Span.Start.Line);
    }

    [Fact]
    public void A_synonym_only_a_statement_that_may_run_creates_stands_for_its_target()
    {
        // If it doesn't run there is no synonym, and a read through the name fails rather than reads another object.
        var read = Read(("bin.sql", "if object_id(N'shop.bin') is null create synonym shop.bin for shop.bin_small;"));
        var two = Read(("a.sql", "if object_id(N'shop.bin') is null create synonym shop.bin for shop.bin_small;"), ("b.sql", "if object_id(N'shop.bin') is null create synonym shop.bin for shop.bin_large;"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal("shop.bin_small", Target(read));
        Assert.Equal(SourceCodes.DefinedTwice, Assert.Single(two.Diagnostics).Code);
        Assert.Empty(two.Model.Synonyms);
    }

    private const string Counts = "Latin1_General_100_CS_AS";
    private const string Ignores = "Latin1_General_100_CI_AS";

    /// <summary>A definition, and one of a name in another case that the server takes without an error whether the two are one or not.</summary>
    public static TheoryData<string, string> InAnotherCase { get; } = new()
    {
        { "create procedure shop.Item as select 1 as v;", "create or alter procedure shop.item as select 'a' as v;" },
        { "create procedure shop.Item as select 1 as v;", "create or alter procedure SHOP.Item as select 'a' as v;" },
        { "create or alter procedure shop.Item as select 1 as v;", "create or alter procedure shop.item as select 'a' as v;" },
        { "create view shop.Item as select 1 as v;", "create or alter view shop.item as select 'a' as v;" },
        { "create function shop.Item() returns int as begin return 1 end;", "create or alter function shop.item() returns varchar(5) as begin return 'a' end;" },
        { "create procedure shop.Item as select 1 as v;", "alter procedure shop.item as select 'a' as v;" },
        { "alter procedure shop.Item as select 1 as v;", "alter procedure shop.item as select 'a' as v;" },
        { "create view shop.Item as select 1 as v;", "alter view shop.item as select 'a' as v;" },
        { "alter view shop.Item as select 1 as v;", "alter view shop.item as select 'a' as v;" },
        { "create function shop.Item() returns int as begin return 1 end;", "alter function shop.item() returns varchar(5) as begin return 'a' end;" },
        { "create procedure shop.Item as select 1 as v;", "drop procedure if exists shop.item;\nGO\ncreate procedure shop.item as select 'a' as v;" },
        { "create view shop.Item as select 1 as v;", "if object_id('shop.item') is not null drop view shop.item;\nGO\ncreate view shop.item as select 'a' as v;" },
    };

    [Theory]
    [MemberData(nameof(InAnotherCase))]
    public void A_definition_in_another_case_is_a_second_object_where_case_counts_and_a_doubt_where_that_is_not_known(string first, string second)
    {
        var script = $"{first}\nGO\n{second}";

        var replaced = ReadUnder(Ignores, script);
        Assert.Empty(replaced.Diagnostics);
        Assert.Null(Item(replaced).Redefinition);
        Assert.NotEqual(1, Item(replaced).At);

        var twice = Assert.Single(ReadUnder(Counts, script).Diagnostics);
        Assert.Equal(SourceCodes.DefinedTwice, twice.Code);
        Assert.Contains("differ only in case", twice.Message, StringComparison.Ordinal);

        var either = ReadUnder(null, script);
        Assert.Empty(either.Diagnostics);
        Assert.Equal(new ObjectName("shop", "Item").ToString(), Item(either).Redefinition?.InAnotherCaseThan?.ToString());
    }

    [Theory]
    [InlineData("alter procedure shop.item as select 'b' as v;")]
    [InlineData("create or alter procedure shop.item as select 'b' as v;")]
    [InlineData("create or alter procedure shop.Item as select 'b' as v;")]
    [InlineData("drop procedure shop.item;")]
    [InlineData("drop procedure shop.item;\nGO\ncreate procedure shop.item as select 'b' as v;")]
    public void Nothing_later_in_the_script_settles_whether_two_names_are_one_object(string later)
    {
        var read = ReadUnder(null, $"create procedure shop.Item as select 1 as v;\nGO\ncreate or alter procedure shop.item as select 'a' as v;\nGO\n{later}");

        Assert.Empty(read.Diagnostics);
        Assert.NotNull(Item(read).Redefinition?.InAnotherCaseThan);
    }

    [Theory]
    [InlineData("drop procedure if exists shop.item;\nGO\ncreate procedure shop.Item as select 1 as v;")]
    public void A_name_in_another_case_that_finds_nothing_is_no_doubt(string script)
    {
        var read = ReadUnder(null, script);

        Assert.Empty(read.Diagnostics);
        Assert.Null(Item(read).Redefinition);
    }

    [Theory]
    [InlineData("alter table shop.item add constraint pk_item primary key (id);")]
    [InlineData("create unique index ux_item on shop.item (id);")]
    public void A_key_added_to_a_table_in_another_case_is_the_tables_only_where_case_is_ignored(string added)
    {
        var script = $"create table shop.Item (id int not null);\nGO\n{added}";

        Assert.Single(Assert.Single(ReadUnder(Ignores, script).Model.Tables).UniqueKeys);
        Assert.Empty(Assert.Single(ReadUnder(Counts, script).Model.Tables).UniqueKeys);
        Assert.Empty(Assert.Single(ReadUnder(null, script).Model.Tables).UniqueKeys);
        Assert.Single(Assert.Single(ReadUnder(null, script.Replace("item (id)", "Item (id)", StringComparison.Ordinal).Replace("shop.item", "shop.Item", StringComparison.Ordinal)).Model.Tables).UniqueKeys);
    }

    [Fact]
    public void A_check_validated_or_a_mask_dropped_through_a_name_in_another_case_counts_only_where_case_is_ignored()
    {
        const string script = "create table shop.Item (s varchar(9) masked with (function = 'default()') null, constraint ck_s check (s in ('a', 'b')));\nGO\n"
            + "alter table shop.Item nocheck constraint all;\nGO\nalter table shop.item with check check constraint all;\nGO\nalter table shop.item alter column s drop masked;";

        var ignored = Assert.Single(ReadUnder(Ignores, script).Model.Tables);
        Assert.Null(Assert.Single(ignored.Checks).DisabledAt);
        Assert.Null(Assert.Single(ignored.Columns).Mask);
        foreach (var collation in new[] { Counts, null })
        {
            var table = Assert.Single(ReadUnder(collation, script).Model.Tables);
            Assert.NotNull(Assert.Single(table.Checks).DisabledAt);
            Assert.NotNull(Assert.Single(table.Columns).Mask);
        }
    }

    /// <summary>A definition, and a string that makes an object of its name in another case.</summary>
    public static TheoryData<string, string> InAString { get; } = new()
    {
        { "create procedure shop.Item as select 1 as v;", "if object_id('shop.item') is null exec('create procedure shop.item as select ''a'' as v');" },
        { "create procedure shop.Item as select 1 as v;", "exec('create or alter procedure shop.item as select ''a'' as v');" },
        { "create or alter procedure shop.Item as select 1 as v;", "exec sp_executesql N'create procedure SHOP.Item as select ''a'' as v';" },
        { "create view shop.Item as select 1 as v;", "if object_id('shop.item') is null exec('create view shop.item as select ''a'' as v');" },
        { "create view shop.Item as select 1 as v;", "exec('create or alter view shop.item as select ''a'' as v');" },
        { "create function shop.Item() returns int as begin return 1 end;", "if object_id('shop.item') is null exec('create function shop.item() returns varchar(5) as begin return ''a'' end');" },
        { "create function shop.Item() returns int as begin return 1 end;", "exec('create or alter function shop.item() returns varchar(5) as begin return ''a'' end');" },
        { "create view shop.Item as select 1 as v;", "if object_id('shop.item') is null exec('create procedure shop.item as return 0');" },
    };

    [Theory]
    [MemberData(nameof(InAString))]
    public void A_definition_beside_one_in_another_case_that_a_string_makes_is_doubted_unless_case_is_ignored(string definition, string made)
    {
        // Two objects where case counts, in either order: the string's statement is refused or replaces the definition only where case doesn't.
        foreach (var script in new[] { $"{definition}\nGO\n{made}", $"{made}\nGO\n{definition}" })
        {
            foreach (var collation in new[] { Counts, null })
            {
                var read = ReadUnder(collation, script);
                Assert.Empty(read.Diagnostics);
                Assert.Equal(new ObjectName("shop", "Item").ToString(), Item(read).Redefinition?.InAnotherCaseThan?.ToString());
            }

            Assert.Null(Item(ReadUnder(Ignores, script)).Redefinition?.InAnotherCaseThan);
        }
    }

    [Theory]
    [InlineData(Counts, true)]
    [InlineData(null, true)]
    [InlineData(Ignores, false)]
    public void A_view_that_a_create_schema_in_a_string_makes_is_one_that_the_string_makes(string? collation, bool isDoubted)
    {
        var read = ReadUnder(collation, "exec('create schema shop create view Item as select 1 as v');\nGO\ncreate or alter view shop.item as select 'a' as v;");

        Assert.Empty(read.Diagnostics);
        Assert.Equal(isDoubted ? new ObjectName("shop", "item").ToString() : null, Item(read).Redefinition?.InAnotherCaseThan?.ToString());
        Assert.Equal(isDoubted, Item(read).Redefinition is not null);
    }

    [Theory]
    [InlineData(Counts, true)]
    [InlineData(null, true)]
    [InlineData(Ignores, false)]
    public void A_table_beside_a_view_in_another_case_that_a_string_makes_is_doubted_unless_case_is_ignored(string? collation, bool isDoubted)
    {
        var read = ReadUnder(collation, "create table shop.Item (v int not null);\nGO\nif object_id('shop.item') is null exec('create view shop.item as select ''a'' as v');");

        Assert.Empty(read.Diagnostics);
        Assert.Equal(isDoubted ? [new ObjectName("shop", "Item").ToString()] : [], read.Model.TableRedefinitions.Select(r => r.InAnotherCaseThan?.ToString()));
    }

    [Theory]
    [InlineData("alter procedure shop.Item as select 1 as v;\nGO\nif object_id('shop.item') is null exec('create procedure shop.item as select ''a'' as v');")]
    [InlineData("if object_id('shop.item') is null exec('create procedure shop.item as select ''a'' as v');\nGO\nalter procedure shop.Item as select 1 as v;")]
    [InlineData("if object_id('shop.Item') is null exec('create procedure shop.Item as return 0');\nGO\nalter procedure shop.Item as select 1 as v;\nGO\nif object_id('shop.item') is null exec('create procedure shop.item as select ''a'' as v');")]
    [InlineData("exec('create procedure shop.Item as return 0');\nGO\nexec('create procedure shop.item as return 0');\nGO\nalter procedure shop.Item as select 1 as v;\nGO\nalter procedure shop.item as select 'a' as v;")]
    [InlineData("create procedure shop.Item as select 1 as v;\nGO\nif object_id('shop.item') is null exec('create procedure shop.item as return 0');\nGO\nalter procedure shop.item as select 'a' as v;")]
    [InlineData("alter view shop.Item as select 1 as v;\nGO\nif object_id('shop.item') is null exec('create view shop.item as select ''a'' as v');")]
    [InlineData("exec('create view shop.Item as select 0 as v');\nGO\nexec('create view shop.item as select 0 as v');\nGO\nalter view shop.Item as select 1 as v;\nGO\nalter view shop.item as select 'a' as v;")]
    [InlineData("create view shop.Item as select 1 as v;\nGO\nif object_id('shop.item') is null exec('create view shop.item as select 0 as v');\nGO\nalter view shop.item as select 'a' as v;")]
    [InlineData("create function shop.Item() returns int as begin return 1 end;\nGO\nif object_id('shop.item') is null exec('create function shop.item() returns int as begin return 0 end');\nGO\nalter function shop.item() returns varchar(5) as begin return 'a' end;")]
    public void An_altered_object_beside_one_in_another_case_that_a_string_makes_is_doubted_unless_case_is_ignored(string script)
    {
        // The altered object may stand before the script, which shows nothing of it, so an ALTER doesn't say that the string's object is its own.
        foreach (var collation in new[] { Counts, null })
        {
            // Where the script's own statements define both names and case counts, that is an error, as any two such definitions are.
            var read = ReadUnder(collation, script);
            if (collation is not null && read.Diagnostics.Count > 0)
            {
                Assert.All(read.Diagnostics, d => Assert.Equal(SourceCodes.DefinedTwice, d.Code));
                continue;
            }

            Assert.Empty(read.Diagnostics);
            Assert.NotNull(Item(read).Redefinition?.InAnotherCaseThan);
        }

        Assert.Null(Item(ReadUnder(Ignores, script)).Redefinition);
    }

    [Theory]
    [InlineData("if object_id('shop.Item') is null exec('create procedure shop.Item as return 0');\nGO\nalter procedure shop.Item as select 1 as v;")]
    [InlineData("if object_id('shop.Item') is null exec('create procedure shop.Item as return 0');\nGO\ncreate or alter procedure shop.Item as select 1 as v;")]
    public void A_stub_that_a_string_makes_in_the_definitions_own_case_leaves_the_definition(string script)
    {
        foreach (var collation in new[] { Counts, Ignores, null })
        {
            var read = ReadUnder(collation, script);
            Assert.Empty(read.Diagnostics);
            Assert.Null(Item(read).Redefinition);
        }
    }

    private static (Redefinition? Redefinition, int At) Item(SchemaReadResult read)
    {
        var item = Assert.Single(read.Model.Procedures.Concat<SchemaObject>(read.Model.Functions).Concat(read.Model.Views));
        return (item switch { Procedure procedure => procedure.Redefinition, Function function => function.Redefinition, View view => view.Redefinition, _ => null }, item.Span.Start.Line);
    }
}
