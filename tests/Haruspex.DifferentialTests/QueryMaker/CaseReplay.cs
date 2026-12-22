using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Runs a kept case again, in a transaction rolled back after it, and says whether its status is still true.</summary>
internal static class CaseReplay
{
    /// <summary>What is wrong with the case's status, or null when it still says what happens.</summary>
    /// <param name="session">A session in a database of the test's own, empty of the case's schema.</param>
    /// <param name="known">The case.</param>
    /// <param name="infer">Infers the procedure from its text, a scratch folder and the schema's script (<see cref="Inference.Infer(string, string, string)"/>).</param>
    public static async Task<string?> WhatIsWrongAsync(ScratchSession session, KnownCase known, Func<string, string, string, Inferred> infer)
    {
        var folder = Path.Combine(Path.GetTempPath(), "hxqm1-case-" + Guid.NewGuid().ToString("N"));
        if (infer(known.Create, folder, known.Schema) is not { Ir: { } ir, Object: { } target })
            return known.IsOpen ? "haruspex no longer reads it: mark it fixed, if that is the fix" : null;

        var broken = new List<string>();
        await ExecuteAsync(session, "BEGIN TRANSACTION;").ConfigureAwait(false);
        try
        {
            foreach (var batch in Deployer.Batches(known.Schema).Append(known.Rows).Append(known.Create).Where(b => !string.IsNullOrWhiteSpace(b)))
                await ExecuteAsync(session, batch).ConfigureAwait(false);
            var described = await Batch.DescribeAsync(session, known.Procedure, CancellationToken.None).ConfigureAwait(false);
            broken.AddRange(Batch.TypeDifferences(ir, target, described).Select(d => d.Signature));
            var results = await ProcedureRunner.RunBatchAsync(session, known.Call).ConfigureAwait(false);
            broken.AddRange(IrValidator.Validate(ir, known.Procedure, results).Violations.Select(Batch.Signature));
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

    private static async Task ExecuteAsync(DatabaseSession session, string sql)
    {
        await using var command = session.Command(sql);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
