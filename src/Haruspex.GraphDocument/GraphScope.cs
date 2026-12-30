namespace Haruspex.GraphDocument;

/// <summary>How far a doubt goes. The scopes are closed: a new one raises the format's version.</summary>
public enum GraphScope
{
    /// <summary>Any object may be concerned.</summary>
    Any,

    /// <summary>Only an object that may have one of the names given.</summary>
    Names,

    /// <summary>It names another server or database, and what that does here isn't known.</summary>
    Outside,
}
