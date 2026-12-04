using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace Haruspex.Tests.Sources;

/// <summary>
/// An assembly a test writes for itself: metadata alone, with the name, version and references given, written with
/// System.Reflection.Metadata, so that what haruspex reads of an assembly's bytes can be shown without compiling one. It holds no
/// code, so the server would refuse it; the tests that run a CLR type on the server compile a real one (the differential tests'
/// <c>ClrAssembly</c>).
/// </summary>
internal static class TestClrAssembly
{
    /// <summary>The assembly's bytes; the same for the same arguments.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="version">Its version.</param>
    /// <param name="references">The names of the assemblies it refers to.</param>
    public static byte[] Bytes(string name, string version = "1.0.0.0", params string[] references)
    {
        var metadata = new MetadataBuilder();
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{name} {version} {string.Join(' ', references)}"))[..16]);
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(id), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), Version.Parse(version), default, default, default, AssemblyHashAlgorithm.Sha1);
        foreach (var reference in references)
            metadata.AddAssemblyReference(metadata.GetOrAddString(reference), new Version(4, 0, 0, 0), default, default, default, default);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var image = new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(),
            new MetadataRootBuilder(metadata),
            new BlobBuilder(),
            deterministicIdProvider: _ => new BlobContentId(id, 1));
        var bytes = new BlobBuilder();
        image.Serialize(bytes);
        return bytes.ToArray();
    }

    /// <summary>The bytes as a T-SQL binary literal.</summary>
    public static string Literal(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    /// <summary>The SHA-256 of the bytes, in lower-case hexadecimal, as the IR holds it.</summary>
    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
