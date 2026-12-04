namespace Haruspex.SqlServer.Model;

/// <summary>What an assembly may do on the server (<c>WITH PERMISSION_SET</c>).</summary>
public enum ClrPermissionSet
{
    /// <summary><c>SAFE</c>: computation and data within the server only; the default.</summary>
    Safe,

    /// <summary><c>EXTERNAL_ACCESS</c>: also files, the network and the registry.</summary>
    ExternalAccess,

    /// <summary><c>UNSAFE</c>: also unmanaged code.</summary>
    Unsafe,
}
