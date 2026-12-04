using Haruspex.Collections;

namespace Haruspex.SqlServer.Model;

/// <summary>What an assembly is, read from its bytes.</summary>
/// <param name="Version">Its version, from its own metadata (<c>1.0.0.0</c>).</param>
/// <param name="Sha256">The SHA-256 of its bytes, in lower-case hexadecimal.</param>
/// <param name="PermissionSet">What it may do on the server, as <c>WITH PERMISSION_SET</c> says; <c>SAFE</c> when it says nothing.</param>
/// <param name="References">
/// The names of the assemblies it refers to, as its metadata names them, sorted and without case-only repeats, leaving out the
/// libraries the server supplies itself (<see cref="ClrServerLibraries"/>): each one left must be an assembly of the database.
/// </param>
public sealed record ClrAssemblyDefinition(string Version, string Sha256, ClrPermissionSet PermissionSet, EquatableArray<string> References);
