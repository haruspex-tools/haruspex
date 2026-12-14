namespace Haruspex.SqlServer.Model;

/// <summary>
/// The events of <c>sys.trigger_event_types</c> that a statement haruspex follows may raise, which a DDL trigger may fire for. A
/// statement of any other event (<c>CREATE VIEW</c>, <c>UPDATE STATISTICS</c>, <c>GRANT</c>) is not followed, so its event is not
/// named here.
/// </summary>
[Flags]
public enum DdlEvents
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary><c>CREATE_TABLE</c>: a <c>CREATE TABLE</c>, or a <c>SELECT … INTO</c> a permanent table.</summary>
    CreateTable = 1,

    /// <summary><c>ALTER_TABLE</c>.</summary>
    AlterTable = 2,

    /// <summary><c>DROP_TABLE</c>.</summary>
    DropTable = 4,

    /// <summary><c>CREATE_INDEX</c>.</summary>
    CreateIndex = 8,

    /// <summary><c>ALTER_INDEX</c>.</summary>
    AlterIndex = 16,

    /// <summary><c>DROP_INDEX</c>.</summary>
    DropIndex = 32,

    /// <summary><c>ALTER_FULLTEXT_INDEX</c>.</summary>
    AlterFullTextIndex = 64,

    /// <summary><c>DROP_LOGIN</c>, an event of the server's, which only a trigger <c>ON ALL SERVER</c> can name.</summary>
    DropLogin = 128,

    /// <summary>Every event here: what a trigger is taken to fire for when an event it names isn't known.</summary>
    Any = CreateTable | AlterTable | DropTable | CreateIndex | AlterIndex | DropIndex | AlterFullTextIndex | DropLogin,
}
