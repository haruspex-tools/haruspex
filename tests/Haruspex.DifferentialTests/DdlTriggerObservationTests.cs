using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.DifferentialTests;

/// <summary>
/// DDL triggers on the server: which statements fire one, and what one does to the body that fired it. Every trigger here is
/// <c>ON DATABASE</c>, made in the test's own transaction and rolled back with it: one <c>ON ALL SERVER</c> would be everyone's.
/// Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class DdlTriggerObservationTests(SqlServerFixture server)
{
    private async Task<string> Run(string[] setup, string call) => (await ObservedCall.Run(server, setup, call)).ToString();

    /// <summary>The events haruspex follows, as the server names them.</summary>
    private static readonly Dictionary<string, DdlEvents> Followed = new(StringComparer.Ordinal)
    {
        ["CREATE_TABLE"] = DdlEvents.CreateTable,
        ["ALTER_TABLE"] = DdlEvents.AlterTable,
        ["DROP_TABLE"] = DdlEvents.DropTable,
        ["CREATE_INDEX"] = DdlEvents.CreateIndex,
        ["ALTER_INDEX"] = DdlEvents.AlterIndex,
        ["DROP_INDEX"] = DdlEvents.DropIndex,
        ["ALTER_FULLTEXT_INDEX"] = DdlEvents.AlterFullTextIndex,
        ["DROP_LOGIN"] = DdlEvents.DropLogin,
    };

    /// <summary>
    /// Every number in the server's own list covers what the events under it are, and no more. A number a later server adds is one
    /// <see cref="DdlEventTypes"/> doesn't know, which covers everything, so this fails, naming it: each must be looked at, in case
    /// a statement haruspex follows raises it.
    /// </summary>
    [Fact]
    public async Task Every_event_type_of_the_server_covers_what_its_group_says()
    {
        var listed = (await Run([], "SELECT e.type, e.type_name, ISNULL(e.parent_type, 0) AS parent FROM sys.trigger_event_types AS e ORDER BY e.type;"))
            ["type,type_name,parent: ".Length..].Split(';').Select(r => r.Split(','))
            .Select(r => (Type: int.Parse(r[0], CultureInfo.InvariantCulture), Name: r[1], Parent: int.Parse(r[2], CultureInfo.InvariantCulture)))
            .ToList();
        var under = listed.ToLookup(e => e.Parent);
        DdlEvents Below(int type, string name) => under[type].Aggregate(Followed.GetValueOrDefault(name), (events, e) => events | Below(e.Type, e.Name));

        Assert.True(listed.Count > 300, $"{listed.Count} event types");
        Assert.Equal(Followed.Keys.Order(StringComparer.Ordinal), listed.Select(e => e.Name).Where(Followed.ContainsKey).Order(StringComparer.Ordinal));
        Assert.Equal([], listed.Where(e => DdlEventTypes.Covered(e.Type) != Below(e.Type, e.Name)).Select(e => $"{e.Type} {e.Name} covers {Below(e.Type, e.Name)}, not {DdlEventTypes.Covered(e.Type)}"));
    }
}
