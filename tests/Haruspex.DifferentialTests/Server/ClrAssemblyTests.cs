namespace Haruspex.DifferentialTests.Server;

/// <summary>When the CLR test assembly can't be compiled where the tests run, which skips the tests that need it, saying why.</summary>
public class ClrAssemblyTests
{
    [Fact]
    public void A_build_that_recorded_no_dotnet_host_is_named_as_the_reason_the_clr_tests_skip() =>
        Assert.Contains("DOTNET_HOST_PATH", ClrAssembly.WhyNotCompiledWith("", "/sdk/csc.dll", _ => true), StringComparison.Ordinal);

    [Fact]
    public void A_host_or_compiler_that_is_not_there_is_named_as_the_reason_the_clr_tests_skip()
    {
        Assert.Contains("/gone/dotnet", ClrAssembly.WhyNotCompiledWith("/gone/dotnet", "/sdk/csc.dll", p => p != "/gone/dotnet"), StringComparison.Ordinal);
        Assert.Contains("/gone/csc.dll", ClrAssembly.WhyNotCompiledWith("/sdk/dotnet", "/gone/csc.dll", p => p != "/gone/csc.dll"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_dotnet_build_that_built_these_tests_can_compile_the_clr_test_assembly() => Assert.Null(ClrAssembly.WhyNotCompiled);
}
