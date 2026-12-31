using System.Globalization;

namespace Haruspex.Tests.Inference;

// A variable a module doesn't declare refuses it as its text is parsed (docs/decisions/0296).
public partial class RefusedObjectTests
{
    [Fact]
    public void A_variable_a_procedure_does_not_declare_refuses_it_wherever_it_stands()
    {
        var bodies = UndeclaredVariables.Bodies;
        var said = Refusals(Inferred("Latin1_General_100_CI_AS", UndeclaredVariables.Schema, [.. bodies.Select(b => b.Body)])).ToLookup(w => w.Message[..w.Message.IndexOf(':', StringComparison.Ordinal)], w => ErrorNamed.Match(w.Message).Groups[1].Value);
        var wrong = new List<string>();
        foreach (var (i, (body, error)) in bodies.Index())
        {
            var given = string.Join(" and ", said[$"dbo.p{i + 1}"]);
            if (given != (error?.ToString(CultureInfo.InvariantCulture) ?? ""))
                wrong.Add($"{body}: {given} for {error}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void A_variable_a_module_of_any_kind_does_not_declare_refuses_it()
    {
        foreach (var (module, error) in UndeclaredVariables.Modules)
            Assert.Equal((module, error?.ToString(CultureInfo.InvariantCulture) ?? ""), (module, string.Join(" and ", Errors($"{UndeclaredVariables.Schema}\nGO\n{module}", "dbo.p"))));
    }

    [Theory]
    [InlineData("SELECT @nope AS a", "it uses the variable @nope without declaring it, which SQL Server refuses (error 137), so the procedure cannot be created; declare it, or write the name of one it declares")]
    [InlineData("SELECT a FROM @nope", "it uses the table variable @nope without declaring it, which SQL Server refuses (error 1087), so the procedure cannot be created; declare it, or write the name of one it declares")]
    [InlineData("DECLARE @a int = 1, @b int = @a; SELECT @b AS a", "it uses the variable @a before the end of its DECLARE, which SQL Server refuses (error 137), so the procedure cannot be created; declare it in a statement before that")]
    public void A_variable_that_is_not_declared_is_named_in_the_warning_and_leaves_the_procedure_unknown(string body, string message)
    {
        var outcome = Inferred("Latin1_General_100_CI_AS", "CREATE TABLE dbo.k (id int);", body);

        Assert.StartsWith("dbo.p1: " + message, Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        Assert.Contains(outcome.Expected().Unknowns, u => u.Detail.Contains("which SQL Server refuses (error 1", StringComparison.Ordinal));
    }
}
