using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// What a DDL trigger covers of the events haruspex follows (<see cref="DdlEvents"/>), from the number
/// <c>sys.trigger_event_types</c> gives each event and group of events. ScriptDom's enumerations have the same numbers, and a
/// package writes them, so both are read here.
/// </summary>
/// <remarks>
/// Every number SQL Server 2025 has is listed, and any other covers everything: a later server may add an event to a group, or a
/// group that holds one of these events, and a trigger that names it would otherwise be taken to fire for nothing. The list is held
/// against the server's own (Every_event_type_of_the_server_covers_what_its_group_says).
/// </remarks>
public static class DdlEventTypes
{
    private const DdlEvents Tables = DdlEvents.CreateTable | DdlEvents.AlterTable | DdlEvents.DropTable;

    private const DdlEvents Indexes = DdlEvents.CreateIndex | DdlEvents.AlterIndex | DdlEvents.DropIndex | DdlEvents.AlterFullTextIndex;

    /// <summary>The events haruspex follows that a trigger <c>FOR</c> this event or group fires for; every one for a number not known.</summary>
    /// <param name="type">The event's or group's number.</param>
    public static DdlEvents Covered(int type) => type switch
    {
        21 => DdlEvents.CreateTable,
        22 => DdlEvents.AlterTable,
        23 => DdlEvents.DropTable,
        24 => DdlEvents.CreateIndex,
        25 => DdlEvents.AlterIndex,
        26 => DdlEvents.DropIndex,
        213 => DdlEvents.AlterFullTextIndex,
        146 => DdlEvents.DropLogin,

        // DDL_EVENTS, DDL_DATABASE_LEVEL_EVENTS, DDL_TABLE_VIEW_EVENTS, DDL_TABLE_EVENTS and DDL_INDEX_EVENTS.
        10001 => DdlEvents.Any,
        10016 or 10017 => Tables | Indexes,
        10018 => Tables,
        10020 => Indexes,

        // DDL_SERVER_LEVEL_EVENTS, DDL_SERVER_SECURITY_EVENTS and DDL_LOGIN_EVENTS.
        10002 or 10005 or 10006 => DdlEvents.DropLogin,

        // Every other event, such as CREATE_STATISTICS (27) and CREATE_JSON_INDEX (347), then every other group.
        (>= 27 and <= 29) or 34 or 36 or (>= 41 and <= 43) or (>= 51 and <= 53) or (>= 61 and <= 63) or (>= 71 and <= 74) or 76 or 91 or 93
            or (>= 101 and <= 103) or (>= 131 and <= 139) or (>= 141 and <= 145) or (>= 151 and <= 154) or (>= 156 and <= 159)
            or (>= 161 and <= 172) or (>= 174 and <= 179) or (>= 181 and <= 183) or (>= 191 and <= 199) or (>= 201 and <= 212)
            or (>= 214 and <= 249) or (>= 251 and <= 347)
            or (>= 10003 and <= 10067) or (>= 10069 and <= 10084) => DdlEvents.None,
        _ => DdlEvents.Any,
    };
}
