namespace Haruspex.SqlServer.Model;

/// <summary>When a <see cref="Redefinition"/>'s statement runs beside the object's definition, as far as the source says.</summary>
public enum RedefinitionTiming
{
    /// <summary>In another script of the source than the definition, and nothing says which runs first.</summary>
    AnotherScript,

    /// <summary>In the script that defines the object, whose order is known, but the change is one the model doesn't apply.</summary>
    SameScript,

    /// <summary>In a script every deployment runs, before or after the definitions, whose changes the model doesn't apply.</summary>
    Deployment,

    /// <summary>In a module's body or an application's query file, which may run at any time or never.</summary>
    AnyTime,
}
