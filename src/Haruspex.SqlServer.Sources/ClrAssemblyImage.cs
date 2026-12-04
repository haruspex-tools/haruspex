using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What an assembly's bytes say it is (<see cref="ClrAssemblyDefinition"/>): its SHA-256, and its version and references from its
/// own metadata, read with System.Reflection.Metadata, which is part of .NET itself. Nothing in it is loaded or run.
/// </summary>
internal static class ClrAssemblyImage
{
    /// <summary>
    /// The definition of the assembly <paramref name="name"/> the database creates from <paramref name="bytes"/>; null when they are
    /// not an assembly, or are one whose own name isn't <paramref name="name"/>, which the server refuses, so that nothing is said of
    /// what was not read.
    /// </summary>
    /// <param name="name">Its name in the database.</param>
    /// <param name="bytes">Its bytes.</param>
    /// <param name="permissionSet">Its permission set.</param>
    public static ClrAssemblyDefinition? Read(string name, byte[] bytes, ClrPermissionSet permissionSet)
    {
        try
        {
            using var reader = new PEReader(new MemoryStream(bytes, writable: false));
            if (!reader.HasMetadata)
                return null;
            var metadata = reader.GetMetadataReader();
            if (!metadata.IsAssembly)
                return null;
            var assembly = metadata.GetAssemblyDefinition();
            if (!string.Equals(metadata.GetString(assembly.Name), name, StringComparison.OrdinalIgnoreCase))
                return null;
            var references = metadata.AssemblyReferences
                .Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name))
                .Where(r => !ClrServerLibraries.Names.Contains(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal);
            return new ClrAssemblyDefinition(assembly.Version.ToString(), Convert.ToHexStringLower(SHA256.HashData(bytes)), permissionSet, [.. references]);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The bytes a binary literal (<c>0x4D5A…</c>) writes; null when it isn't one.</summary>
    /// <param name="literal">The literal, as written.</param>
    public static byte[]? Bytes(string literal)
    {
        var digits = literal.Trim();
        if (!digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return Convert.FromHexString(digits.AsSpan(2));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
