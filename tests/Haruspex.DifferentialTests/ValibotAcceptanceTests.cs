using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Valibot;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The generated Valibot meets real data, as the generated Zod does (<see cref="ZodAcceptanceTests"/>, whose remarks say how each
/// value is handed over): every run's output goes through the schema emitted for its procedure, in Node, against the pinned
/// Valibot, in the default module, whose objects strip keys they don't know, and in the one emitted with
/// <see cref="ValibotObjects.Strict"/>. Valibot's checks are its own, and the patterns written in place of Zod's GUID, date and time
/// checks are the emitter's, so a pattern that refused a value the server returns fails here.
/// </summary>
public class ValibotAcceptanceTests(SqlServerFixture server)
{
    public static TheoryData<string> Fixtures { get; } = [.. Runs.Fixtures];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task The_generated_valibot_accepts_every_output(string fixture)
    {
        var (accepted, output, why) = await Accept(fixture, Fixture.Named(fixture).Ir);
        Assert.True(accepted, $"The generated Valibot rejected real output ({why}):\n{output}");
    }

    /// <summary>
    /// The plant <see cref="ZodAcceptanceTests.A_key_named_wrongly_fails_the_strict_zod"/> makes, in Valibot: every key <c>FOR JSON</c>
    /// leaves out when null, named wrongly, which only the strict module refuses.
    /// </summary>
    [Fact]
    public async Task A_key_named_wrongly_fails_the_strict_valibot()
    {
        var document = Fixture.Named("meters").Ir;
        var misnamed = document with
        {
            Types = document.Types.ToDictionary(
                t => t.Key,
                t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Presence == IrPresence.OmittedWhenNull ? f with { Name = f.Name + "_" } : f)] },
                StringComparer.Ordinal),
        };
        Assert.NotEqual(document.Types, misnamed.Types);

        var (accepted, output, _) = await Accept("meters", misnamed);
        Assert.False(accepted, "The strict Valibot accepted output whose keys it names wrongly.");
        var rejections = output.Split('\n').Where(l => l.Contains(" rejected the output", StringComparison.Ordinal) || l.Contains(" dropped ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(rejections);
        Assert.All(rejections, l => Assert.Contains("(strict) rejected the output", l, StringComparison.Ordinal));
    }

    /// <summary>
    /// A plant: every nullable column of a row emitted as never null. Real output holds nulls in such columns, so the generated
    /// Valibot must refuse it.
    /// </summary>
    [Fact]
    public async Task A_nullable_column_emitted_as_never_null_fails()
    {
        var document = Fixture.Named("meters").Ir;
        var planted = document with
        {
            Types = document.Types.ToDictionary(
                t => t.Key,
                t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Presence == IrPresence.Always ? f with { NullableBecause = [] } : f)] },
                StringComparer.Ordinal),
        };
        Assert.NotEqual(document.Types, planted.Types);

        var (accepted, _, _) = await Accept("meters", planted);
        Assert.False(accepted, "The generated Valibot accepted nulls in columns it says are never null.");
    }

    private Task<(bool Accepted, string Output, string? Why)> Accept(string fixture, IrDocument document) =>
        ZodAcceptanceTests.Accept(server, fixture, document, "valibot", ValibotEmitter.Emit(document).Expected(), ValibotEmitter.Emit(document, new ValibotOptions { Objects = ValibotObjects.Strict }).Expected());
}
