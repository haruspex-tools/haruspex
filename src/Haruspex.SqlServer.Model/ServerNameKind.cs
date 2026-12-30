namespace Haruspex.SqlServer.Model;

/// <summary>What of the server's own a name means (<see cref="ServerNames"/>).</summary>
public enum ServerNameKind
{
    /// <summary>One of the 38 compatibility views, such as <c>sysfiles</c>.</summary>
    View,

    /// <summary>A procedure of <c>sys</c> whose name begins with <c>sp_</c>.</summary>
    Procedure,

    /// <summary>A procedure of <c>sys</c> whose name begins with <c>xp_</c>.</summary>
    ExtendedProcedure,

    /// <summary>A function of <c>sys</c> whose name begins with <c>fn_</c>.</summary>
    Function,
}
