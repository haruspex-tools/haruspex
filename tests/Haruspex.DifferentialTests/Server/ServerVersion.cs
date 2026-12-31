namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A version of SQL Server the tests know: 2025, which they run on unless told otherwise, and 2022, which lacks some of its constructs
/// (<see cref="ServerFeature"/>). <c>HARUSPEX_TEST_SQLSERVER_VERSION</c> chooses the one a container is started from.
/// </summary>
/// <param name="Year">The version's name: <c>2025</c>.</param>
/// <param name="Major">Its major version, as <c>SERVERPROPERTY('ProductMajorVersion')</c> gives it.</param>
/// <param name="Image">The pinned image, by digest.</param>
/// <param name="TopLevel">The highest compatibility level it has, which its databases start at.</param>
public sealed record ServerVersion(int Year, int Major, string Image, int TopLevel)
{
    public const string Variable = "HARUSPEX_TEST_SQLSERVER_VERSION";

    public static ServerVersion V2025 { get; } = new(2025, 17, SqlServerFixture.Image, 170);

    public static ServerVersion V2022 { get; } = new(2022, 16, SqlServerFixture.OlderImage, 160);

    /// <summary>The versions the tests know, the newest first.</summary>
    public static IReadOnlyList<ServerVersion> All { get; } = [V2025, V2022];

    /// <summary>The version this run's containers are of.</summary>
    public static ServerVersion Chosen { get; } = Named(Environment.GetEnvironmentVariable(Variable));

    /// <summary>The version a value of <see cref="Variable"/> names: 2025 where it is not set.</summary>
    /// <exception cref="InvalidOperationException">It names none.</exception>
    internal static ServerVersion Named(string? year) => string.IsNullOrWhiteSpace(year)
        ? V2025
        : All.FirstOrDefault(v => year.Trim() == v.ToString()) ?? throw new InvalidOperationException($"{Variable} is {year}, and the tests know {string.Join(" and ", All)}.");

    /// <summary>The version whose server says it has the major version <paramref name="major"/>.</summary>
    /// <exception cref="InvalidOperationException">The tests know none.</exception>
    internal static ServerVersion OfMajor(int major) => All.FirstOrDefault(v => v.Major == major)
        ?? throw new InvalidOperationException($"The server's major version is {major}, and the tests know SQL Server {string.Join(" and ", All)}.");

    public override string ToString() => Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
