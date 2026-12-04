namespace Haruspex.Ir;

/// <summary>What the server lets an assembly's code do: <c>PERMISSION_SET</c>, <c>SAFE</c> when it is not given.</summary>
public enum IrPermissionSet
{
    /// <summary><c>SAFE</c>: computation and local data only.</summary>
    Safe,

    /// <summary><c>EXTERNAL_ACCESS</c>: also files, the network and the registry.</summary>
    ExternalAccess,

    /// <summary><c>UNSAFE</c>: also unmanaged code.</summary>
    Unsafe,
}
