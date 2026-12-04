namespace Haruspex.Tests.Surface;

/// <summary>
/// A table of deprecations of invented names, each an old spelling of a real one, which only the tests hold: the mechanism is
/// proved on them, whatever the table haruspex ships (<see cref="Deprecations.Shipped"/>) holds. Each new name is real, so a run
/// that uses the old one can be compared with a run of the new. A test fails if the shipped table ever shares an old name with this
/// one (<c>DeprecationTableTests</c>).
/// </summary>
internal static class InventedDeprecations
{
    /// <summary>The version the invented names were first deprecated in, so that each is removed in 0.2.0.</summary>
    public const string Since = "0.1.0";

    public static Deprecation OutFolder { get; } = new(DeprecatedKind.ConfigKey, "", "outFolder", "out", Since);

    public static Deprecation TypeName { get; } = new(DeprecatedKind.ConfigKey, "procedures.*", "typeName", "name", Since);

    public static Deprecation Loose { get; } = new(DeprecatedKind.ConfigValue, "objects", "loose", "strip", Since);

    public static Deprecation JsonSchemaEmitter { get; } = new(DeprecatedKind.ConfigValue, "emit[]", "jsonschema", "json-schema", Since);

    public static Deprecation Build { get; } = new(DeprecatedKind.Command, "", "build", "generate", Since);

    public static Deprecation Output { get; } = new(DeprecatedKind.Option, "generate", "--output", "--out", Since);

    public static Deprecation CheckOutput { get; } = new(DeprecatedKind.Option, "check", "--output", "--out", Since);

    public static Deprecation ShortD { get; } = new(DeprecatedKind.Option, "generate", "-d", "-o", Since);

    public static Deprecation Actions { get; } = new(DeprecatedKind.EnvironmentVariable, "", "HARUSPEX_GITHUB_ACTIONS", "GITHUB_ACTIONS", Since);

    /// <summary>Every invented deprecation.</summary>
    public static IReadOnlyList<Deprecation> Own { get; } = [OutFolder, TypeName, Loose, JsonSchemaEmitter, Build, Output, CheckOutput, ShortD, Actions];

    /// <summary>
    /// The shipped table with the invented deprecations added, as a build that shipped them would hold them: so a check proved on
    /// it holds beside every real entry, and a real entry doesn't fail the checks of the invented ones.
    /// </summary>
    public static Deprecations Table { get; } = new([.. Deprecations.Shipped.Entries, .. Own]);
}
