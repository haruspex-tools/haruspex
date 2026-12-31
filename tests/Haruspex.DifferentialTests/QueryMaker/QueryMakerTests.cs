using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The query maker's own tests, which need no server: they run with the rest of the suite.</summary>
public class QueryMakerTests
{
    [Fact]
    public void The_same_seed_gives_the_same_procedures_and_data_byte_for_byte()
    {
        var first = Enumerable.Range(1, 50).Select(new Generator(7).Procedure).Select(p => p.Text).ToList();
        var again = Enumerable.Range(1, 50).Select(new Generator(7).Procedure).Select(p => p.Text).ToList();
        var other = Enumerable.Range(1, 50).Select(new Generator(8).Procedure).Select(p => p.Text).ToList();

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
        Assert.Equal(DataMaker.Sets(7).Select(s => s.Script), DataMaker.Sets(7).Select(s => s.Script));
        Assert.NotEqual(DataMaker.Sets(7).Select(s => s.Script), DataMaker.Sets(8).Select(s => s.Script));
    }

    [Fact]
    public void A_procedure_does_not_depend_on_the_ones_made_before_it()
    {
        var generator = new Generator(11);
        var alone = generator.Procedure(9).Text;
        foreach (var i in Enumerable.Range(1, 8))
            _ = generator.Procedure(i);

        Assert.Equal(alone, generator.Procedure(9).Text);
    }

    [Fact]
    public void Haruspex_reads_every_generated_procedure_without_an_error()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N"));
        var generator = new Generator(3);
        var refused = Enumerable.Range(1, 100)
            .Select(generator.Procedure)
            .Select(p => (p, Inference.Infer(p.Text, Path.Combine(scratch, p.Name), generator.Database.Script, declared: false)))
            .Where(r => r.Item2.Refusal is not null)
            .Select(r => $"{r.p.Name}: {r.Item2.Refusal}\n{r.p.Text}")
            .ToList();

        Assert.True(refused.Count == 0, "haruspex refused generated procedures:\n" + string.Join("\n", refused));
    }

    [Fact]
    public void A_share_of_procedures_uses_a_form_haruspex_does_not_model()
    {
        var share = Enumerable.Range(1, 400).Select(new Generator(5).Procedure).Count(p => p.Unmodelled) / 400.0;

        Assert.InRange(share, Generator.UnmodelledShare - 0.05, Generator.UnmodelledShare + 0.05);
    }

    [Theory]
    // A form counted is not a form written: the aggregates once sat behind a condition that was never true, while the batches
    // counted a "group:aggregate" for every query meant to hold one.
    [InlineData(@"\bCOUNT\(\*\)(?! OVER)")]
    [InlineData(@"\bCOUNT\(\*\) OVER")]
    [InlineData(@"\bCOUNT_BIG\(\*\)")]
    [InlineData(@"\bSUM\(")]
    [InlineData(@"\bAVG\(")]
    [InlineData(@"\bMIN\(")]
    [InlineData(@"\bMAX\(")]
    [InlineData(@"\b(STDEV|VAR)P?\(")]
    [InlineData(@"\bPRODUCT\(")]
    [InlineData(@"\bGROUP BY CUBE\b")]
    [InlineData(@"\bGROUP BY GROUPING SETS\b")]
    [InlineData(@"\bROWS (BETWEEN|UNBOUNDED)\b")]
    [InlineData(@"\bWITH TIES\b")]
    [InlineData(@"\bFROM q\d+ AS r WHERE\b")]
    [InlineData(@"\b(ANY|ALL) \(")]
    [InlineData(@"\bIS (NOT )?DISTINCT FROM\b")]
    [InlineData(@"\bTRY_CAST\(")]
    [InlineData(@"\bTRY_CONVERT\(")]
    [InlineData(@"\b(STRING_SPLIT|GENERATE_SERIES|REGEXP_SPLIT_TO_TABLE|REGEXP_MATCHES)\(")]
    [InlineData(@"\bPIVOT \(")]
    [InlineData(@"\bUNPIVOT \(")]
    [InlineData(@"\bLAST_VALUE\(")]
    [InlineData(@"\bPERCENTILE_(CONT|DISC)\(")]
    [InlineData(@"OUTER APPLY \(qm\.\w+ AS t\d+\n")]
    [InlineData(@"(LEFT|RIGHT|FULL) JOIN \(qm\.\w+ AS t\d+\n")]
    [InlineData(@"\bSTRING_AGG\(")]
    [InlineData(@"\bJSON_ARRAYAGG\(")]
    [InlineData(@"\bJSON_OBJECTAGG\(")]
    [InlineData(@"\b(ROW_NUMBER|RANK|DENSE_RANK|NTILE)\(")]
    [InlineData(@"\b(LAG|LEAD|FIRST_VALUE)\(")]
    [InlineData(@"\bHAVING t\d+\.\w+ IS NOT NULL")]
    [InlineData(@"\bAPPROX_PERCENTILE_(CONT|DISC)\(")]
    [InlineData(@"\bROWS BETWEEN (2 PRECEDING AND 1 PRECEDING|1 FOLLOWING AND 2 FOLLOWING)")]
    [InlineData(@"\bEXEC qm\.callee\d\b[^;]*;")]
    [InlineData(@"\bEXEC qm\.callee\d\b[^;]* WITH RESULT SETS \(\(")]
    [InlineData(@"\bINSERT INTO @t\d+ \([^)]*\) EXEC qm\.callee\d")]
    [InlineData(@"\bINSERT INTO #t\d+ \([^)]*\) EXEC qm\.callee\d")]
    [InlineData(@"\bEXEC \(N'")]
    [InlineData(@"\bEXEC sp_executesql N'")]
    [InlineData(@"\bINSERT INTO [@#]t\d+ \([^)]*\) EXEC \(N'")]
    [InlineData(@"\bINSERT INTO [@#]t\d+ \([^)]*\) EXEC sp_executesql N'")]
    [InlineData(@"\b(ROLLUP|CUBE|GROUPING SETS) \(\([^)]+,")]
    [InlineData(@"\bGROUP BY [^\n]+, (ROLLUP|CUBE) \(")]
    [InlineData(@"\bGROUPING SETS \((ROLLUP|CUBE) \(")]
    [InlineData(@"\bGROUPING\(")]
    [InlineData(@"\bGROUPING_ID\(")]
    [InlineData(@"\bHAVING GROUPING")]
    [InlineData(@"\bGROUP BY [^\n]*(ISNULL|CASE|LEFT)\b")]
    [InlineData(@"\)\n(UNION ALL|UNION|EXCEPT|INTERSECT)\n")]
    [InlineData(@"\n(UNION ALL|UNION|EXCEPT|INTERSECT)\n\(")]
    [InlineData(@"\bCAST\(NULL AS [^)]+\)?\) AS u\d")]
    [InlineData(@"UNPIVOT \(v FOR w IN \([^)]*\)\) AS p\d+")]
    [InlineData(@"\bCHECKSUM\(NEWID\(\)\)")]
    [InlineData(@"\bWHERE [a-z]\d+\.by_chance\b")]
    [InlineData(@"\b[A-Z]\d+\.[A-Z]")]
    [InlineData(@"\bqm\.[A-Z]")]
    [InlineData(@"@A\d\b")]
    [InlineData(@" RETURNING json\b")]
    public void Every_aggregate_and_window_function_is_written_often_enough_for_a_batch_to_meet_it(string form)
    {
        var written = Enumerable.Range(1, 1000).Select(new Generator(31).Procedure).Count(p => System.Text.RegularExpressions.Regex.IsMatch(p.Text, form));

        Assert.True(written >= 5, $"{form} is in {written} of 1,000 procedures.");
    }

    [Fact]
    public void Some_comparisons_have_sides_of_two_types_the_server_converts()
    {
        var written = Enumerable.Range(1, 1000).Select(new Generator(31).Procedure).Count(p => p.Forms.Contains("compare:two-families"));

        Assert.InRange(written, 50, 500);
    }

    [Fact]
    public void Most_queries_that_make_one_group_of_every_row_hold_an_aggregate()
    {
        var one = Enumerable.Range(1, 1000).Select(new Generator(31).Procedure).Where(p => p.Forms.Contains("group:aggregate")).ToList();

        Assert.InRange(one.Count(p => p.Forms.Contains("aggregate")) / (double)one.Count, 0.7, 1);
    }

    [Fact]
    public void The_schema_the_generator_knows_is_the_one_the_script_creates()
    {
        // Each table read whole, as haruspex reads the script: the same columns, in order, of the same types; and every column
        // the generator thinks NOT NULL and not computed is never null.
        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N"));
        foreach (var table in Schema.Tables)
        {
            var inferred = Inference.Infer($"CREATE PROCEDURE qm.read_all AS SELECT * FROM {table.Name};", scratch);
            var ir = inferred.Ir ?? throw new InvalidOperationException(inferred.Refusal);
            var row = (IrRef)((IrArray)inferred.Object!.Results![0].Type).Items;
            var fields = ir.Types[row.Name].Fields;

            Assert.Equal(table.Columns.Select(c => c.Name), fields.Select(f => f.Name));
            Assert.Equal(table.Columns.Select(c => c.Type.Replace(" ", "", StringComparison.Ordinal)),
                // A json column is JSON text, with no SQL type of its own in the IR.
                fields.Select(f => f.Type is IrJsonText ? "json" : ((IrScalar)f.Type).Sql!.Replace(" ", "", StringComparison.Ordinal)));
            foreach (var (column, field) in table.Columns.Zip(fields))
            {
                if (!column.Computed)
                    Assert.True(column.Nullable == (field.NullableBecause.Count > 0), $"{table.Name}.{column.Name}");
            }
        }
    }

    [Fact]
    public void Every_data_set_keeps_the_schema_s_keys_and_foreign_keys()
    {
        foreach (var set in DataMaker.Sets(13).Concat(DataMaker.Sets(14)))
        {
            var stations = set.Rows.Where(r => r.Table == Schema.Station).Select(r => r["station_id"]).ToList();
            var instruments = set.Rows.Where(r => r.Table == Schema.Instrument).Select(r => r["instrument_id"]).ToList();
            Assert.Equal(stations.Count, stations.Distinct().Count());
            Assert.Equal(instruments.Count, instruments.Distinct().Count());
            Assert.All(set.Rows.Where(r => r.Table == Schema.Instrument), r => Assert.True(r["station_id"] == "NULL" || stations.Contains(r["station_id"])));
            Assert.All(set.Rows.Where(r => r.Table == Schema.Reading), r => Assert.Contains(r["instrument_id"], instruments));
        }
    }

    [Fact]
    public void A_claim_broken_in_two_rows_or_columns_is_one_finding()
    {
        var first = new Validation.Violation("qm.p0001", "results[0][3].c2", "a value that is never null", "null");
        var second = new Validation.Violation("qm.p0007", "results[0][11].c5", "a value that is never null", "null");
        var elsewhere = new Validation.Violation("qm.p0001", "results[1][0].c2", "a value that is never null", "null");

        Assert.Equal(Batch.Signature(first), Batch.Signature(second));
        Assert.NotEqual(Batch.Signature(first), Batch.Signature(elsewhere));
    }

    [Fact]
    public async Task The_shrinker_keeps_only_what_the_failure_needs()
    {
        // A planted failure: any body that still calls LEN fails, whatever the data.
        var procedure = Enumerable.Range(1, 2000).Select(new Generator(21).Procedure).First(p => p.Text.Contains("LEN(", StringComparison.Ordinal) && p.Text.Length > 400);
        var data = DataMaker.Sets(21)[1];
        static Task<bool> Fails(Node body, DataSet _) => Task.FromResult(body.ToString().Contains("LEN(", StringComparison.Ordinal));

        var (body, shrunk, _) = await Shrinker.ShrinkAsync(procedure.Body, data, Fails, budget: 5000);

        Assert.Contains("LEN(", body.ToString(), StringComparison.Ordinal);
        Assert.True(body.ToString().Length < 120, body.ToString());
        Assert.Empty(shrunk.Rows);
    }

    [Fact]
    public async Task The_shrinker_stops_when_its_time_is_over_and_keeps_what_it_reached()
    {
        var procedure = new Generator(21).Procedure(1);
        var tries = 0;
        Task<bool> Fails(Node body, DataSet _)
        {
            tries++;
            return Task.FromResult(true);
        }

        var (body, _, counted) = await Shrinker.ShrinkAsync(procedure.Body, DataMaker.Sets(21)[1], Fails, budget: 5000, outOfTime: () => tries >= 3);

        Assert.Equal(3, tries);
        Assert.Equal(3, counted);
        Assert.True(body.ToString().Length < procedure.Body.ToString().Length);
    }

    [Fact]
    public void Every_CTE_a_generated_procedure_defines_is_read()
    {
        // The server refuses a CTE that nothing reads (422).
        foreach (var procedure in Enumerable.Range(1, 400).Select(new Generator(17).Procedure))
        {
            var text = procedure.Text;
            foreach (System.Text.RegularExpressions.Match defined in System.Text.RegularExpressions.Regex.Matches(text, @"\b(q\d+) AS \("))
                Assert.True(text.Contains($"{defined.Groups[1].Value} AS r", StringComparison.Ordinal), $"{procedure.Name} defines {defined.Groups[1].Value} and never reads it:\n{text}");
        }
    }

    [Fact]
    public async Task The_shrinker_drops_a_form_appended_to_the_only_statement()
    {
        // The unmodelled form goes on the last statement when no place came up for it; it is optional, so a failure elsewhere
        // shrinks without it.
        var procedure = Enumerable.Range(1, 400).Select(new Generator(23).Procedure)
            .First(p => p.Text.Contains("SQL_VARIANT_PROPERTY(", StringComparison.Ordinal) && p.Text.Contains("SELECT ", StringComparison.Ordinal));
        static Task<bool> Fails(Node body, DataSet _) => Task.FromResult(body.ToString().Contains("SELECT", StringComparison.Ordinal));

        var (body, _, _) = await Shrinker.ShrinkAsync(procedure.Body, DataMaker.Sets(23)[0], Fails, budget: 5000);

        Assert.DoesNotContain("SQL_VARIANT_PROPERTY", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Some_writes_have_as_their_target_an_applied_query_of_one_row()
    {
        // A_row_joined_to_many_is_output_once_and_top_1_limits_only_on_the_written_tables_way (DmlObservationTests): the TOP (1)
        // on an APPLY's right side limits the rows for each row of its left, not the write, so a write whose target is that
        // query may change many rows. A TOP (1) beside the written table never tests it.
        var shape = new System.Text.RegularExpressions.Regex(@"^(UPDATE|DELETE) (a\d+)\b[\s\S]*\n(CROSS|OUTER) APPLY \(SELECT TOP \(1\) [\s\S]*\) AS \2\b", System.Text.RegularExpressions.RegexOptions.Multiline);
        var writes = Enumerable.Range(1, 400).Select(new Generator(23).Procedure).Where(p => shape.IsMatch(p.Text)).ToList();

        Assert.Contains(writes, p => p.Text.Contains("UPDATE a", StringComparison.Ordinal));
        Assert.Contains(writes, p => p.Text.Contains("DELETE a", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_shrinker_puts_a_branch_in_place_of_its_if()
    {
        var procedure = Enumerable.Range(1, 400).Select(new Generator(23).Procedure)
            .First(p => p.Forms.Contains("flow:if-else") && !p.Text.Contains("RETURN", StringComparison.Ordinal));
        static Task<bool> Fails(Node body, DataSet _) => Task.FromResult(body.ToString().Contains("SELECT", StringComparison.Ordinal));

        var (body, _, _) = await Shrinker.ShrinkAsync(procedure.Body, DataMaker.Sets(23)[0], Fails, budget: 5000);

        Assert.DoesNotContain("IF ", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Several_values_of_json_are_set_aside_only_where_the_ir_claims_no_bound_on_the_rows()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N"));
        var many = Inference.Infer("CREATE PROCEDURE qm.p AS SELECT s.name AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", Path.Combine(scratch, "many"));
        var one = Inference.Infer("CREATE PROCEDURE qm.p AS SELECT TOP (1) s.name AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", Path.Combine(scratch, "one"));
        var several = new Validation.Violation("qm.p", "results[0]", "valid JSON", "{\"c1\":\"a\"},{\"c1\":\"b\"} (',' is invalid after a single JSON value. Expected end of data.)");
        var broken = several with { Value = "{\"c1\": (Expected a value.)" };

        Assert.NotNull(KnownDifferences.Of(several, many));
        Assert.Null(KnownDifferences.Of(several, one));
        Assert.Null(KnownDifferences.Of(broken, many));
    }

    [Fact]
    public void Several_values_of_json_are_a_finding_where_haruspex_does_not_warn_of_them()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N"));
        var result = Inference.Infer("CREATE PROCEDURE qm.p AS SELECT s.name AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", Path.Combine(scratch, "result"));
        var column = Inference.Infer("CREATE PROCEDURE qm.p AS SELECT (SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1;", Path.Combine(scratch, "column"));
        var ofResult = new Validation.Violation("qm.p", "results[0]", "valid JSON", "{\"c1\":\"a\"},{\"c1\":\"b\"} (',' is invalid after a single JSON value. Expected end of data.)");
        var ofColumn = new Validation.Violation("qm.p", "results[0][0].c1", "a string holding JSON", "\"{\\\"c1\\\":false},{\\\"c1\\\":true}\"");

        Assert.True(result.SeveralObjects);
        Assert.NotNull(KnownDifferences.Of(ofResult, result));
        Assert.Null(KnownDifferences.Of(ofResult, result with { SeveralObjects = false }));
        Assert.True(column.SeveralObjects);
        Assert.NotNull(KnownDifferences.Of(ofColumn, column));
        Assert.Null(KnownDifferences.Of(ofColumn, column with { SeveralObjects = false }));
    }

    // A set one of two statements returns fits neither's columns, and the text of several objects is what breaks the claim of the
    // one that returned it, whichever of the two the IR lists last.
    [Theory]
    [InlineData("SELECT (SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1", "SELECT CAST(NULL AS time(0)) AS c1", true)]
    [InlineData("SELECT CAST(NULL AS time(0)) AS c1", "SELECT (SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1", true)]
    [InlineData("SELECT (SELECT TOP (1) s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1", "SELECT CAST(NULL AS time(0)) AS c1", false)]
    [InlineData("SELECT CAST(1 AS int) AS c1", "SELECT CAST(NULL AS time(0)) AS c1", false)]
    public void Several_objects_in_a_column_of_one_of_two_statements_are_set_aside_only_where_haruspex_warns(string first, string second, bool setAside)
    {
        var inferred = Inference.Infer(
            $"CREATE PROCEDURE qm.p @p int AS IF @p = 1 {first}; ELSE {second};",
            Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));

        var violations = Validation.IrValidator.Validate(inferred.Ir!, "qm.p", [new(["c1"], [["{\"c1\":false},{\"c1\":true}"]])]).Violations;

        Assert.NotEmpty(violations);
        Assert.All(violations, v => Assert.Equal(setAside, KnownDifferences.Of(v, inferred) is not null));
    }

    [Fact]
    public void Another_claim_broken_beside_several_objects_is_a_finding_in_a_column_of_one_of_two_statements()
    {
        const string Json = "(SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1";
        var inferred = Inference.Infer(
            $"CREATE PROCEDURE qm.p @p int AS IF @p = 1 SELECT {Json}, 1 AS c2; ELSE SELECT CAST(NULL AS time(0)) AS c1, 2 AS c2;",
            Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));

        var violations = Validation.IrValidator.Validate(inferred.Ir!, "qm.p", [new(["c1", "c2"], [["{\"c1\":false},{\"c1\":true}", null]])]).Violations;

        Assert.True(inferred.SeveralObjects);
        Assert.Contains(violations, v => KnownDifferences.Of(v, inferred) is null);
    }

    [Theory]
    [InlineData("claim results[1][].c*: never null", "claim results[0][].c*: never null", true)]
    [InlineData("claim results[1][].c*: never null", "claim results[1][].c*: at most one row", false)]
    [InlineData("claim results[0]: valid JSON", "claim results[0][].c*: a string holding JSON", false)]
    [InlineData("claim results: 2 result set(s)", "claim results: 2 result set(s)", true)]
    public void The_shrinker_takes_a_claim_broken_in_another_result_set_for_the_same(string one, string other, bool same) =>
        Assert.Equal(same, Batch.SameClaim(one, other));

    [Theory]
    [InlineData("\"{\\\"c1\\\":false},{\\\"c1\\\":true}\"", true)]
    [InlineData("\"{\\\"c1\\\":false}\"", false)]
    [InlineData("\"{\\\"c1\\\":false},1\"", false)]
    [InlineData("\"{\\\"c1\\\":fal\"", false)]
    [InlineData("\"x\"", false)]
    [InlineData("42", false)]
    public void Only_a_column_s_text_of_several_objects_is_set_aside_as_without_array_wrapper(string value, bool setAside)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N"));
        var target = Inference.Infer("CREATE PROCEDURE qm.p AS SELECT (SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1;", scratch);
        var violation = new Validation.Violation("qm.p", "results[0][0].c1", "a string holding JSON", value);

        Assert.Equal(setAside, KnownDifferences.Of(violation, target) is not null);
    }

    [Fact]
    public void A_long_text_of_several_objects_is_set_aside_though_the_report_cuts_it_short()
    {
        var inferred = Inference.Infer(
            "CREATE PROCEDURE qm.p AS SELECT (SELECT s.active AS c1 FROM qm.station AS s FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c1;",
            Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")));
        var text = string.Join(",", Enumerable.Repeat("{\"c1\":false}", 40));

        var violation = Assert.Single(Validation.IrValidator.Validate(inferred.Ir!, "qm.p", [new(["c1"], [[text]])]).Violations);

        Assert.EndsWith("...\"", violation.Value, StringComparison.Ordinal);
        Assert.Equal(KnownDifferences.WithoutArrayWrapperColumn, KnownDifferences.Of(violation, inferred));
    }
}
