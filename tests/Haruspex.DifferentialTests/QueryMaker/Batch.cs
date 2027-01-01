using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// One batch of the query maker: generates procedures and data from a seed, deploys them into a database of the batch's own,
/// infers each procedure with haruspex, runs it on every data set and checks the output against the IR with
/// <see cref="IrValidator"/>, then shrinks what broke. README.md says how to run one and how to read its report.
/// </summary>
internal static partial class Batch
{
    public static async Task<BatchReport> RunAsync(int seed, BatchOptions options, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        var report = new BatchReport(seed);
        var schema = SchemaMaker.For(seed);
        var declared = CallerSession.IsDeclaredFor(seed);
        var generator = new Generator(seed, schema);
        var procedures = Enumerable.Range(1, options.Procedures).Select(generator.Procedure).ToList();
        var sets = DataMaker.Sets(seed, schema);
        report.Generated = procedures.Count;
        report.Unmodelled = procedures.Count(p => p.Unmodelled);
        report.Written = schema.Writable;
        report.Declared = declared;
        report.Digest = Digest(schema, procedures, sets);
        foreach (var form in procedures.SelectMany(p => p.Forms))
            BatchReport.Count(report.Forms, form);

        var scratch = Path.Combine(Path.GetTempPath(), "hxqm1-" + Guid.NewGuid().ToString("N"));
        var inferred = procedures.ToDictionary(p => p.Name, p => Inference.Infer(p.Text, Path.Combine(scratch, p.Name), schema.Script, declared), StringComparer.Ordinal);
        foreach (var (_, result) in inferred)
        {
            if (result.Refusal is { } why)
                BatchReport.Count(report.Refused, why);
        }

        await using var database = await QueryMakerServer.CreateAsync(seed).ConfigureAwait(false);
        foreach (var batch in Deployer.Batches(schema.Script))
            await database.ExecuteAsync(batch, cancel).ConfigureAwait(false);

        var created = new List<GeneratedProcedure>();
        foreach (var procedure in procedures)
        {
            var refusal = await CreateAsync(database, procedure.Text, cancel).ConfigureAwait(false);
            if (refusal is null)
                created.Add(procedure);
            if (!procedure.InDoubt)
            {
                report.MeantValid++;
                if (refusal is not null)
                {
                    BatchReport.Count(report.CreateErrors, Describe(refusal));
                    report.Faults.TryAdd("CREATE " + Describe(refusal), procedure.Text);
                }
            }

            if (inferred[procedure.Name].Crash is { } crash)
                Note(report, new Finding(crash.Signature, crash.Message, procedure, procedure.Body, sets[0], Arguments.For(procedure, seed)) { Declared = declared, Created = refusal is null });

            // Whether the server creates it is held to what haruspex says of it, refused or not.
            if (inferred[procedure.Name] is not { Ir: not null } said)
                continue;
            var error = refusal?.Errors[0].Number;
            var creation = RefusalCheck.Of(said.Refusals, said.Typed, error);
            BatchReport.Count(report.Creations, creation.ToString());
            if (creation == Creation.RefusedThoughTyped)
            {
                BatchReport.Count(report.TypedThoughRefused, Describe(refusal!));
                report.Faults.TryAdd("typed though refused: " + Describe(refusal!), procedure.Text);
            }

            if (RefusalCheck.Finding(said.Refusals, error) is { } wrong)
                Note(report, new Finding(wrong.Signature, wrong.Message, procedure, procedure.Body, sets[0], Arguments.For(procedure, seed)) { Declared = declared });
        }

        report.Created = created.Count;
        var session = await CallerAsync(database, cancel).ConfigureAwait(false);
        try
        {
            // What haruspex claims of each, and what the server describes of its first result set.
            foreach (var procedure in created)
            {
                if (inferred[procedure.Name] is not { Ir: { } ir, Object: { } target })
                    continue;
                report.Inferred++;
                var unknowns = ir.Unknowns.Where(u => u.Object == procedure.Name).Select(u => u.Reason).Distinct().ToList();
                if (target.Results is not null && unknowns.Count == 0)
                    report.Typed++;
                else if (target.Results is not null)
                    report.PartlyUnknown++;

                var described = await DescribeAsync(session, procedure.Name, cancel).ConfigureAwait(false);
                if (described.Count > 0)
                {
                    foreach (var reason in unknowns)
                        BatchReport.Count(report.UnknownsDescribed, reason.ToString());
                    foreach (var (signature, message) in TypeDifferences(ir, target, described, declared, schema.Script, procedure.Text))
                        Note(report, new Finding(signature, message, procedure, procedure.Body, sets[0], Arguments.For(procedure, seed)) { Declared = declared });
                }
            }

            var nulls = new NullsSeen();
            foreach (var set in sets)
            {
                await LoadAsync(database, set, report, cancel).ConfigureAwait(false);
                var loaded = schema.Writable ? await NextIdentityAsync(session).ConfigureAwait(false) : null;
                foreach (var procedure in created)
                {
                    if (clock.Elapsed > options.Limit)
                    {
                        report.StoppedAtBudget = true;
                        break;
                    }

                    if (inferred[procedure.Name] is not { Ir: { } ir, Object: { } target })
                        continue;
                    var arguments = Arguments.For(procedure, seed);
                    report.Calls++;
                    var (results, error, nested) = await CallAsync(session, procedure, arguments).ConfigureAwait(false);
                    if (nested)
                        report.NestedTransactions++;
                    foreach (var form in procedure.Forms.Where(f => f.StartsWith("write:", StringComparison.Ordinal)))
                    {
                        BatchReport.Count(report.WriteCalls, form);
                        if (error is not null)
                            BatchReport.Count(report.WriteErrors, form);
                    }

                    if (error is not null)
                    {
                        BatchReport.Count(report.RunErrors, error);
                        if (error.StartsWith("timeout", StringComparison.Ordinal) || error.StartsWith("connection", StringComparison.Ordinal))
                        {
                            // A call that timed out may leave its connection unusable: the next calls get a new one. A write's
                            // transaction is rolled back with the connection, but not its identity: the set is loaded again.
                            await session.DisposeAsync().ConfigureAwait(false);
#pragma warning disable CA2000 // Disposed in the finally below, as the session it replaces was.
                            session = await CallerAsync(database, cancel).ConfigureAwait(false);
#pragma warning restore CA2000
                            if (procedure.Writes)
                            {
                                await LoadAsync(database, set, null, cancel).ConfigureAwait(false);
                                loaded = await NextIdentityAsync(session).ConfigureAwait(false);
                            }
                        }

                        continue;
                    }

                    report.Validated++;
                    foreach (var claim in Claims.Of(ir, target))
                        BatchReport.Count(report.ClaimsChecked, claim);
                    var checkedCall = IrValidator.Validate(ir, procedure.Name, results!);
                    nulls.Add(procedure.Name, ir, target, checkedCall.Seen);
                    foreach (var violation in checkedCall.Violations)
                    {
                        if (KnownDifferences.Of(violation, inferred[procedure.Name]) is { } known)
                            BatchReport.Count(report.SetAside, $"{known}; {Signature(violation)}");
                        else
                            Note(report, new Finding(Signature(violation), violation.ToString(), procedure, procedure.Body, set, arguments) { Declared = declared });
                    }

                    if (ReturnedTypes.Columns(ir, target, results!).Any())
                        BatchReport.Count(report.ClaimsChecked, "type of a returned column");
                    foreach (var (signature, message) in ReturnedTypes.Differences(ir, target, results!, declared, schema.Script, procedure.Text))
                        Note(report, new Finding(signature, message, procedure, procedure.Body, set, arguments) { Declared = declared });
                }

                if (!schema.Writable)
                    continue;

                // Every write was rolled back and the identity put back: the next reading_id is the one a fresh load gives,
                // one past the rows loaded, and the same as straight after the load.
                var rows = set.Rows.Count(r => r.Table == Schema.Reading);
                var after = await NextIdentityAsync(session).ConfigureAwait(false);
                var refused = report.RowsRefused.Keys.Any(k => k.StartsWith($"qm.reading in {set.Name} ", StringComparison.Ordinal));
                report.IdentityChecks++;
                if (after != loaded || (!refused && loaded != rows + 1))
                    report.IdentityFailures.Add($"{set.Name}: next reading_id {after} after the calls, {loaded} after the load, {rows + 1} for a fresh load of {rows} rows");
            }

            nulls.Report(report);

            // Shrinking, within what is left of the budget: broken claims of values first, as the likelier soundness bugs.
            var ordered = report.Findings.OrderBy(f => f.Signature.StartsWith("claim", StringComparison.Ordinal) ? 0 : 1).ToList();
            report.Findings.Clear();
            report.Findings.AddRange(ordered);
            // A finding that shrinks to an open case is counted, not reported, and takes none of the shrinks meant for new ones.
            var fresh = 0;
            for (var i = 0; i < report.Findings.Count && fresh < options.Shrinks && clock.Elapsed < options.Limit; i++)
            {
                var finding = report.Findings[i];
                var shrink = new ShrinkRun(database, finding, seed, Path.Combine(scratch, "shrink"));
                Node body;
                DataSet data;
                int tries;
                bool hasTwoFaults;
                try
                {
                    (body, data, tries) = await Shrinker.ShrinkAsync(finding.Body, finding.Data, shrink.FailsAsync, options.ShrinkTries, () => clock.Elapsed >= options.Limit).ConfigureAwait(false);
                    hasTwoFaults = RefusalCheck.IsOfAnotherError(finding.Signature) && await shrink.HasTwoFaultsAsync(body, data, () => clock.Elapsed >= options.Limit).ConfigureAwait(false);
                    _ = await shrink.RestoreAsync().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Whatever the shrinker met, the finding stands, whole; a batch that lost its findings would say nothing of them.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    report.Findings[i] = finding with { Message = $"{finding.Message}\n-- shrinking it failed: {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}" };
                    break;
                }

                // The message of the last candidate that failed, which is the case shrunk: the first one's columns and types may be gone.
                finding = finding with { Body = body, Data = data, Shrunk = true, Tries = tries, Message = shrink.Message ?? finding.Message, Signature = shrink.Signature ?? finding.Signature, CutShort = clock.Elapsed >= options.Limit };
                if (KnownCase.All.FirstOrDefault(k => k.IsOpen && finding.Is(k, seed)) is { } known)
                {
                    BatchReport.Count(report.SetAside, $"open case {known.Name}; {finding.Signature}");
                    report.Findings.RemoveAt(i--);
                    continue;
                }

                // The error named is then the server's for the fault named, and its first is the other fault's: no claim is broken (docs/decisions/0305).
                if (hasTwoFaults)
                {
                    BatchReport.Count(report.SetAside, $"two faults; {finding.Signature}");
                    report.Findings.RemoveAt(i--);
                    continue;
                }

                report.Findings[i] = finding;
                fresh++;
            }

            if (clock.Elapsed >= options.Limit)
                report.SetApartNotJudged(KnownCase.All);
        }
        finally
        {
            await session.DisposeAsync().ConfigureAwait(false);
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
        }

        report.Elapsed = clock.Elapsed;
        return report;
    }

    /// <summary>Writes a batch's procedures and data sets to <paramref name="folder"/>, one file each.</summary>
    public static void Dump(int seed, int procedures, string folder)
    {
        Directory.CreateDirectory(folder);
        var schema = SchemaMaker.For(seed);
        File.WriteAllText(Path.Combine(folder, "schema.sql"), schema.Script);
        var generator = new Generator(seed, schema);
        foreach (var procedure in Enumerable.Range(1, procedures).Select(generator.Procedure))
            File.WriteAllText(Path.Combine(folder, procedure.Name + ".sql"), procedure.Text);
        foreach (var set in DataMaker.Sets(seed, schema))
            File.WriteAllText(Path.Combine(folder, "data." + set.Name + ".sql"), set.Script);
    }

    /// <summary>Keeps the first finding of each signature: the rest break the same claim at the same place.</summary>
    private static void Note(BatchReport report, Finding finding)
    {
        // A broken claim of a value is kept from up to three procedures, which shows whether one cause has several shapes; a type
        // the server describes differently from one, since the first batches found many of one cause (the server's folding).
        // One an open case breaks too is kept from more: the first few may all be that case. So is a module refused for another error than the one named, which may have two faults.
        var most = KnownCase.All.Any(k => k.IsOpen && SameClaim(k.Claim, finding.Signature)) ? 12
            : finding.Signature.StartsWith("claim", StringComparison.Ordinal) || RefusalCheck.IsOfAnotherError(finding.Signature) ? 3 : 1;
        if (!report.Findings.Any(f => f.Signature == finding.Signature && f.Procedure.Name == finding.Procedure.Name)
            && report.Findings.Count(f => f.Signature == finding.Signature) < most)
        {
            report.Findings.Add(finding);
        }
    }

    /// <summary>A violation's claim and place, with each row's index, the column's name and the procedure's name left out.</summary>
    public static string Signature(Violation violation)
    {
        var path = RowIndex().Replace(violation.Path, m => m.Groups[1].Success ? m.Value : "[]");
        return "claim " + ColumnName().Replace(path, ".c*") + ": " + violation.Claim;
    }

    /// <summary>
    /// Whether two signatures name the same claim, whichever result set breaks it: dropping a statement before the one that
    /// fails moves its result set up, and the shrinker would otherwise keep a statement that plays no part.
    /// </summary>
    public static bool SameClaim(string one, string other) =>
        string.Equals(ResultIndex().Replace(one, "results[*]"), ResultIndex().Replace(other, "results[*]"), StringComparison.Ordinal);

    [GeneratedRegex(@"\bresults\[\d+\]")]
    private static partial Regex ResultIndex();

    [GeneratedRegex(@"(^results\[\d+\])|\[\d+\]")]
    private static partial Regex RowIndex();

    // The generator names its columns c1, c2 and so on, at every level.
    [GeneratedRegex(@"\.c\d+\b")]
    private static partial Regex ColumnName();

    private static string Digest(DatabaseSchema schema, IEnumerable<GeneratedProcedure> procedures, IEnumerable<DataSet> sets)
    {
        var text = schema.Script + string.Join("\n", procedures.Select(p => p.Text).Concat(sets.Select(s => s.Script)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>A session that sets the callers' options (<see cref="CallerSession"/>).</summary>
    private static async Task<ScratchSession> CallerAsync(ScratchDatabase database, CancellationToken cancel)
    {
        var session = await database.SessionAsync(cancel).ConfigureAwait(false);
        await ExecuteAsync(session, CallerSession.Set).ConfigureAwait(false);
        return session;
    }

    /// <summary>What the server refused a procedure's <c>CREATE</c> for, or null when it created it.</summary>
    private static async Task<SqlException?> CreateAsync(ScratchDatabase database, string text, CancellationToken cancel)
    {
        try
        {
            await database.ExecuteAsync(text, cancel).ConfigureAwait(false);
            return null;
        }
        catch (SqlException e)
        {
            return e;
        }
    }

    /// <summary>
    /// Empties the tables and inserts the set's rows, a table in one round trip, counting those the server refuses. A table with a
    /// refused row is emptied and loaded again row by row, so the others are kept and the refused one is named.
    /// </summary>
    public static async Task<int> LoadAsync(ScratchDatabase database, DataSet set, BatchReport? report, CancellationToken cancel)
    {
        // TRUNCATE empties a table no key refers to and restarts its IDENTITY, which keeps each data set's reading_id the same
        // whatever ran before it; a parent is emptied with DELETE, after its children.
        var tables = set.Schema.Tables;
        // A case may shrink to a schema with no tables, and an empty batch is no batch.
        if (tables.Count > 0)
        {
            await database.ExecuteAsync(
                string.Join(" ", tables.Reverse().Select(t => tables.Any(c => c.ForeignKeys.Any(k => k.Parent == t.Name)) ? $"DELETE FROM {t.Name};" : $"TRUNCATE TABLE {t.Name};")),
                cancel).ConfigureAwait(false);
        }

        var refused = 0;
        foreach (var rows in set.Rows.GroupBy(r => r.Table))
        {
            var key = $"{rows.Key.Name} in {set.Name}";
            try
            {
                await database.ExecuteAsync($"SET XACT_ABORT ON; BEGIN TRANSACTION;\n{string.Join("\n", rows.Select(r => r.Insert))}\nCOMMIT;", cancel).ConfigureAwait(false);
                if (report is not null)
                    BatchReport.Count(report.RowsInserted, key, rows.Count());
                continue;
            }
            catch (SqlException)
            {
                // The rollback doesn't put the identity back.
                if (rows.Key.Columns.Any(c => c.Identity))
                    await database.ExecuteAsync($"TRUNCATE TABLE {rows.Key.Name};", cancel).ConfigureAwait(false);
            }

            foreach (var row in rows)
            {
                try
                {
                    await database.ExecuteAsync(row.Insert, cancel).ConfigureAwait(false);
                    if (report is not null)
                        BatchReport.Count(report.RowsInserted, key);
                }
                catch (SqlException e)
                {
                    refused++;
                    if (report is not null)
                        BatchReport.Count(report.RowsRefused, $"{key} ({Describe(e)})");
                }
            }
        }

        return refused;
    }

    // qm.reading's IDENTITY: its last value given, NULL when none has been since the table was made or truncated.
    private const string LastIdentity = "SELECT CAST(last_value AS bigint) FROM sys.identity_columns WHERE object_id = OBJECT_ID(N'qm.reading');";

    /// <summary>
    /// Calls the procedure and reads every result set, or says why the call failed. A procedure that writes runs in a
    /// transaction always rolled back after it, so the next call sees the data set as loaded; whether the rollback found more
    /// than one level of transaction open is <c>Nested</c>.
    /// </summary>
    public static async Task<(IReadOnlyList<ObservedResultSet>? Results, string? Error, bool Nested)> CallAsync(ScratchSession session, GeneratedProcedure procedure, IReadOnlyList<Argument> arguments)
    {
        if (!procedure.Writes)
        {
            var (results, error) = await ReadAsync(session, procedure, arguments).ConfigureAwait(false);
            return (results, error, false);
        }

        try
        {
            var before = await ScalarAsync(session, LastIdentity).ConfigureAwait(false);
            await ExecuteAsync(session, "BEGIN TRANSACTION;").ConfigureAwait(false);
            (IReadOnlyList<ObservedResultSet>? Results, string? Error) call = (null, null);
            var nested = false;
            try
            {
                call = await ReadAsync(session, procedure, arguments).ConfigureAwait(false);
            }
            finally
            {
                // A call that failed part way may leave the transaction doomed, or another opened: all are rolled back.
                nested = await ScalarAsync(session, "SELECT CAST(@@TRANCOUNT AS bigint);").ConfigureAwait(false) > 1;
                await ExecuteAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;").ConfigureAwait(false);
                await RestoreIdentityAsync(session, before).ConfigureAwait(false);
            }

            return (call.Results, call.Error, nested);
        }
        catch (SqlException e)
        {
            return (null, "connection: " + Describe(e), false);
        }
        catch (InvalidOperationException e)
        {
            return (null, "connection: " + e.Message, false);
        }
    }

    /// <summary>
    /// Puts qm.reading's IDENTITY back as it was, which a rollback doesn't. RESEED gives <c>n</c> itself next when no row has
    /// been inserted since the table was made or truncated, and <c>n + 1</c> otherwise, and a rolled-back insert counts as one
    /// (observed): so it is reseeded only when a call moved it, to its value before, or to 0 when it had none, which makes the
    /// next 1, as after a fresh load.
    /// </summary>
    private static async Task RestoreIdentityAsync(ScratchSession session, long? before)
    {
        var after = await ScalarAsync(session, LastIdentity).ConfigureAwait(false);
        if (after != before)
            await ExecuteAsync(session, $"DBCC CHECKIDENT ('qm.reading', RESEED, {(before ?? 0).ToString(CultureInfo.InvariantCulture)}) WITH NO_INFOMSGS;").ConfigureAwait(false);
    }

    /// <summary>The reading_id the next insert gets, from an insert rolled back, with the identity put back after it.</summary>
    public static async Task<long?> NextIdentityAsync(ScratchSession session)
    {
        var before = await ScalarAsync(session, LastIdentity).ConfigureAwait(false);
        var next = await ScalarAsync(session, """
            BEGIN TRANSACTION;
            INSERT INTO qm.instrument (instrument_id, kind, tag) VALUES (4242424242, 1, CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier));
            INSERT INTO qm.reading (instrument_id, taken_at, flag) VALUES (4242424242, CAST('2032-02-02T02:02:02.02+00:00' AS datetimeoffset(2)), 'A');
            SELECT CAST(SCOPE_IDENTITY() AS bigint);
            ROLLBACK;
            """).ConfigureAwait(false);
        await RestoreIdentityAsync(session, before).ConfigureAwait(false);
        return next;
    }

    private static async Task<long?> ScalarAsync(DatabaseSession session, string sql)
    {
        await using var command = session.Command(sql);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is long value ? value : null;
    }

    private static async Task ExecuteAsync(DatabaseSession session, string sql)
    {
        await using var command = session.Command(sql);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task<(IReadOnlyList<ObservedResultSet>? Results, string? Error)> ReadAsync(ScratchSession session, GeneratedProcedure procedure, IReadOnlyList<Argument> arguments)
    {
        var run = new ProcedureRun(procedure.Name, "qm", procedure.Name, arguments.ToDictionary(a => a.Name, a => a.Run, StringComparer.Ordinal));
        try
        {
            return (await ProcedureRunner.RunAsync(session, run).ConfigureAwait(false), null);
        }
        catch (SqlException e)
        {
            return (null, Describe(e));
        }
        catch (InvalidOperationException e)
        {
            return (null, "connection: " + e.Message);
        }
    }

    /// <summary>An error as the counts name it: its number and the start of its message, or a timeout.</summary>
    private static string Describe(SqlException e)
    {
        if (e.Number == -2)
            return "timeout";
        var message = e.Message.Split('\n')[0];
        message = Regex.Replace(message, @"'[^']*'|""[^""]*""|\b\d+\b", "…");
        return $"{e.Number.ToString(CultureInfo.InvariantCulture)} {(message.Length > 90 ? message[..90] : message)}";
    }

    /// <summary>The first result set's columns as the server describes them, by name; empty when it can't describe them.</summary>
    public static async Task<Dictionary<string, string>> DescribeAsync(DatabaseSession session, string procedure, CancellationToken cancel)
    {
        var described = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = session.Command(
            "SELECT ISNULL(name, CONCAT('[#', column_ordinal, ']')), system_type_name " +
            "FROM sys.dm_exec_describe_first_result_set_for_object(OBJECT_ID(@name), 0) WHERE system_type_name IS NOT NULL;");
        command.Parameters.AddWithValue("@name", procedure);
        await using var reader = await command.ExecuteReaderAsync(cancel).ConfigureAwait(false);
        while (await reader.ReadAsync(cancel).ConfigureAwait(false))
            described.TryAdd(reader.GetString(0), reader.GetString(1));
        return described;
    }

    /// <summary>Each column of the first rowset whose SQL type the IR gives differently from the server, as
    /// <c>DescribedTypeTests</c> checks the fixtures, but for a string's length haruspex can't know
    /// (<see cref="ReturnedTypes.MayBeLonger"/>).</summary>
    public static IEnumerable<(string Signature, string Message)> TypeDifferences(IrDocument ir, IrObject target, Dictionary<string, string> described, bool declared, string schema, string procedure)
    {
        if (target.Results is not [{ Encoding: IrEncoding.Rowset, Type: IrArray { Items: IrRef row } }, ..] || !ir.Types.TryGetValue(row.Name, out var type))
            yield break;
        foreach (var (field, i) in type.Fields.Select((f, i) => (f, i)))
        {
            var key = IrValidator.KeyOf(field, i);
            if (field.Type is IrScalar { Sql: { } sql } && described.TryGetValue(key, out var server) && !string.Equals(sql, server, StringComparison.OrdinalIgnoreCase)
                && !ReturnedTypes.MayBeLonger(key, sql, server, declared, schema, procedure))
            {
                // Told apart by the two types' names, not their lengths or digits: decimal(20,4) for numeric(20,4) is one difference.
                var (ours, theirs) = (sql.Split('(')[0], server.Split('(')[0]);
                var signature = string.Equals(ours, theirs, StringComparison.OrdinalIgnoreCase)
                    ? $"type {ours}: the IR's length or digits differ from SQL Server's"
                    : $"type: the IR says {ours}, SQL Server describes {theirs}";
                yield return (signature, $"results[0][].{key}: the IR says {sql}, SQL Server describes {server}");
            }
        }
    }

    /// <summary>Runs a candidate of the shrinker: whether it still breaks the finding's claim.</summary>
    private sealed class ShrinkRun(ScratchDatabase database, Finding finding, int seed, string scratch)
    {
        // A row breaks a claim in a quarter of the calls when two draws must fall one way, so nineteen in twenty times one of ten does.
        private const int CallsByChance = 10;

        private DataSet? loaded;
        private int attempt;

        // The schema whose tables the database holds: the batch's own, until the shrinker drops something from it.
        private string deployed = finding.Data.Schema.Script;

        /// <summary>What the last candidate that failed broke, as the report words it.</summary>
        public string? Message { get; private set; }

        /// <summary>The signature of the last candidate that failed, for a finding of a module's creation: the server's error may be another than the first one's.</summary>
        public string? Signature { get; private set; }

        /// <summary>Whether the finding, shrunk to <paramref name="body"/>, is a module of two faults (<see cref="RefusalCheck.HasTwoFaultsAsync"/>).</summary>
        public async Task<bool> HasTwoFaultsAsync(Node body, DataSet data, Func<bool> outOfTime) =>
            await JudgeAsync(body, data).ConfigureAwait(false) is (var warnings, { } error) && await RefusalCheck.HasTwoFaultsAsync(warnings, error, SmallerAsync(body, data, outOfTime)).ConfigureAwait(false);

        private async IAsyncEnumerable<(IReadOnlyList<string> Warnings, int? Error)> SmallerAsync(Node body, DataSet data, Func<bool> outOfTime)
        {
            foreach (var candidate in Shrinker.Smaller(body).TakeWhile(_ => !outOfTime()))
            {
                if (await JudgeAsync(candidate, data).ConfigureAwait(false) is { } judged)
                    yield return judged;
            }
        }

        /// <summary>What haruspex warns of a body, and the server's first error as it creates it; null where either can't be asked.</summary>
        private async Task<(IReadOnlyList<string> Warnings, int? Error)?> JudgeAsync(Node body, DataSet data)
        {
            var text = finding.Procedure.Create(body);
            if (Written.Outside(data.Schema.Script, text) is not null)
                return null;
            var inferred = Inference.Infer(text, Path.Combine(scratch, (++attempt).ToString(CultureInfo.InvariantCulture)), data.Schema.Script, finding.Declared);
            if (inferred is not { Ir: not null, Object: not null } || !await DeployAsync(data.Schema).ConfigureAwait(false))
                return null;
            await database.ExecuteAsync($"DROP PROCEDURE IF EXISTS {finding.Procedure.Name};", CancellationToken.None).ConfigureAwait(false);
            return (inferred.Refusals, (await CreateAsync(database, text, CancellationToken.None).ConfigureAwait(false))?.Errors[0].Number);
        }

        /// <summary>Puts the schema's tables in the database in place of those there, or says the server refuses them.</summary>
        private async Task<bool> DeployAsync(DatabaseSchema schema)
        {
            if (schema.Script == deployed)
                return true;
            deployed = "";
            loaded = null;
            try
            {
                await database.ExecuteAsync(string.Join(" ", finding.Data.Schema.Callees.Select(c => $"DROP PROCEDURE IF EXISTS {c.Name};")), CancellationToken.None).ConfigureAwait(false);
                await database.ExecuteAsync(string.Join(" ", finding.Data.Schema.Tables.Reverse().Select(t => $"DROP TABLE IF EXISTS {t.Name};")), CancellationToken.None).ConfigureAwait(false);
                // The first batch makes the SQL schema, which stays.
                foreach (var batch in Deployer.Batches(schema.Script).Where(b => !b.Contains("CREATE SCHEMA", StringComparison.Ordinal)))
                    await database.ExecuteAsync(batch, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SqlException)
            {
                return false;
            }

            deployed = schema.Script;
            return true;
        }

        /// <summary>Puts back the schema the batch ran over, for the finding after this one.</summary>
        public Task<bool> RestoreAsync() => DeployAsync(finding.Data.Schema);

        public async Task<bool> FailsAsync(Node body, DataSet data)
        {
            var text = finding.Procedure.Create(body);
            if (Written.Outside(data.Schema.Script, text) is not null)
                return false;
            var inferred = Inference.Infer(text, Path.Combine(scratch, (++attempt).ToString(CultureInfo.InvariantCulture)), data.Schema.Script, finding.Declared);
            if (finding.Signature.StartsWith("crash", StringComparison.Ordinal))
            {
                if (inferred.Crash is not { } crash || crash.Signature != finding.Signature)
                    return false;
                if (finding.Created)
                {
                    if (!await DeployAsync(data.Schema).ConfigureAwait(false))
                        return false;
                    await database.ExecuteAsync($"DROP PROCEDURE IF EXISTS {finding.Procedure.Name};", CancellationToken.None).ConfigureAwait(false);
                    if (await CreateAsync(database, text, CancellationToken.None).ConfigureAwait(false) is not null)
                        return false;
                }

                Message = crash.Message;
                return true;
            }

            if (inferred is not { Ir: { } ir, Object: { } target })
                return false;
            if (!await DeployAsync(data.Schema).ConfigureAwait(false))
                return false;
            await database.ExecuteAsync($"DROP PROCEDURE IF EXISTS {finding.Procedure.Name};", CancellationToken.None).ConfigureAwait(false);
            var refusal = await CreateAsync(database, text, CancellationToken.None).ConfigureAwait(false);
            if (finding.Signature.StartsWith("creation", StringComparison.Ordinal))
            {
                if (RefusalCheck.Finding(inferred.Refusals, refusal?.Errors[0].Number) is not { } wrong || !RefusalCheck.IsSame(finding.Signature, wrong.Signature))
                    return false;
                (Signature, Message) = wrong;
                return true;
            }

            if (refusal is not null)
                return false;

            await using var session = await CallerAsync(database, CancellationToken.None).ConfigureAwait(false);
            if (finding.Signature.StartsWith("type", StringComparison.Ordinal))
            {
                var described = await DescribeAsync(session, finding.Procedure.Name, CancellationToken.None).ConfigureAwait(false);
                var difference = TypeDifferences(ir, target, described, finding.Declared, data.Schema.Script, text).FirstOrDefault(d => d.Signature == finding.Signature);
                Message = difference.Signature is null ? Message : difference.Message;
                return difference.Signature is not null;
            }

            if (!ReferenceEquals(loaded, data))
            {
                if (await LoadAsync(database, data, null, CancellationToken.None).ConfigureAwait(false) > 0)
                {
                    loaded = null;
                    return false;
                }

                loaded = data;
            }

            // A value drawn by chance may break the claim in one call and not in the next.
            for (var left = text.Contains(Generator.Drawn, StringComparison.Ordinal) ? CallsByChance : 1; left > 0; left--)
            {
                if (await BreaksAsync(session, ir, target, inferred, data, text).ConfigureAwait(false))
                    return true;
            }

            return false;
        }

        private async Task<bool> BreaksAsync(ScratchSession session, IrDocument ir, IrObject target, Inferred inferred, DataSet data, string text)
        {
            var (results, error, _) = await CallAsync(session, finding.Procedure, Arguments.For(finding.Procedure, seed)).ConfigureAwait(false);
            if (error is not null)
                return false;
            if (finding.Signature.StartsWith("returned type", StringComparison.Ordinal))
            {
                var difference = ReturnedTypes.Differences(ir, target, results!, finding.Declared, data.Schema.Script, text).FirstOrDefault(d => d.Signature == finding.Signature);
                Message = difference.Signature is null ? Message : difference.Message;
                return difference.Signature is not null;
            }

            var violation = IrValidator.Validate(ir, finding.Procedure.Name, results!).Violations
                .FirstOrDefault(v => SameClaim(Signature(v), finding.Signature) && KnownDifferences.Of(v, inferred) is null);
            Message = violation is null ? Message : violation.ToString();
            return violation is not null;
        }
    }
}
