using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Runs a kept case again, in a transaction rolled back after it, and says whether its status is still true.</summary>
internal static class CaseReplay
{
    /// <summary>What is wrong with the case's status, or null when it still says what happens.</summary>
    /// <param name="session">A session in a database of the test's own, empty of the case's schema.</param>
    /// <param name="known">The case.</param>
    /// <param name="infer">Infers the procedure from its text, a scratch folder, the schema's script and whether the session is declared (<see cref="Inference.Infer(string, string, string, bool)"/>).</param>
    public static async Task<string?> WhatIsWrongAsync(ScratchSession session, KnownCase known, Func<string, string, string, bool, Inferred> infer)
    {
        var folder = Path.Combine(Path.GetTempPath(), "hxqm1-case-" + Guid.NewGuid().ToString("N"));
        var inferred = infer(known.Create, folder, known.Schema, known.Declared);
        if (inferred.Crash is { } crash)
        {
            return known.IsOpen && crash.Signature == known.Claim ? null : $"haruspex crashes on it: {crash.Signature}";
        }

        if (known.IsOpen && known.Claim.StartsWith("crash", StringComparison.Ordinal))
            return "it is open and passes now: mark it fixed";
        if (inferred is not { Ir: { } ir, Object: { } target })
            return known.IsOpen ? "haruspex no longer reads it: mark it fixed, if that is the fix" : null;

        var broken = new List<string>();
        await ExecuteAsync(session, CallerSession.Set).ConfigureAwait(false);
        await ExecuteAsync(session, "BEGIN TRANSACTION;").ConfigureAwait(false);
        try
        {
            foreach (var batch in Deployer.Batches(known.Schema).Append(known.Rows).Where(b => !string.IsNullOrWhiteSpace(b)))
                await ExecuteAsync(session, batch).ConfigureAwait(false);
            var refusal = await CreateAsync(session, known.Create).ConfigureAwait(false);
            if (RefusalCheck.Finding(inferred.Refusals, refusal) is { } wrong)
                broken.Add(wrong.Signature);
            if (refusal is null)
            {
                var described = await Batch.DescribeAsync(session, known.Procedure, CancellationToken.None).ConfigureAwait(false);
                broken.AddRange(Batch.TypeDifferences(ir, target, described, known.Declared, known.Schema, known.Create).Select(d => d.Signature));
                // A value drawn by chance may break the claim in one call and not in the next.
                for (var left = known.Create.Contains(Generator.Drawn, StringComparison.Ordinal) ? 40 : 1; left > 0 && !broken.Any(b => Batch.SameClaim(b, known.Claim)); left--)
                {
                    var results = await ProcedureRunner.RunBatchAsync(session, known.Call).ConfigureAwait(false);
                    broken.AddRange(IrValidator.Validate(ir, known.Procedure, results).Violations.Select(Batch.Signature));
                    broken.AddRange(ReturnedTypes.Differences(ir, target, results, known.Declared, known.Schema, known.Create).Select(d => d.Signature));
                }
            }
            else if (!known.Claim.StartsWith("creation", StringComparison.Ordinal))
            {
                return string.Create(CultureInfo.InvariantCulture, $"SQL Server refuses to create its procedure ({refusal}), so it shows nothing of the claim");
            }
        }
        finally
        {
            await ExecuteAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;").ConfigureAwait(false);
        }

        var fails = broken.Any(b => Batch.SameClaim(b, known.Claim));
        return (known.IsOpen, fails) switch
        {
            (true, false) => "it is open and passes now: mark it fixed" + (broken.Count > 0 ? $", though it breaks {string.Join("; ", broken)}" : ""),
            (false, true) => $"it is fixed and fails again: {known.Claim}",
            _ => null,
        };
    }

    private static async Task<int?> CreateAsync(DatabaseSession session, string create)
    {
        try
        {
            await ExecuteAsync(session, create).ConfigureAwait(false);
            return null;
        }
        catch (SqlException e)
        {
            return e.Errors[0].Number;
        }
    }

    private static async Task ExecuteAsync(DatabaseSession session, string sql)
    {
        await using var command = session.Command(sql);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
