using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// Checks each function declared to return JSON against the project: it must be a CLR scalar function the project defines, returning
/// <c>nvarchar</c> (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
public static class FunctionDeclarationCheck
{
    /// <summary>A problem for each declaration the project can't hold; none when all can.</summary>
    public static IReadOnlyList<Diagnostic> Check(IEnumerable<FunctionDeclaration> functions, DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(model);
        return
        [
            .. functions
                .Where(declared => declared.Column is null)
                .Select(declared => Find(declared.Function, model) is (null, { } problem) ? ConfigCodes.FunctionNotDeclarable.At(declared.At, problem) : null)
                .OfType<Diagnostic>(),
        ];
    }

    /// <summary>
    /// The scalar function <paramref name="name"/>, when its value can be declared; otherwise null and why, as a clause. A declaration
    /// in the config file and one in the SQL are held to the same rules.
    /// </summary>
    /// <remarks>
    /// A T-SQL function's JSON is inferred from its body, where its body is one of the forms read, and a declaration could only
    /// contradict it. A CLR function returns <c>nvarchar</c> or no string at all (6551 for <c>varchar</c> and <c>json</c>,
    /// <c>ClrFunctionObservationTests</c>); <c>nchar</c>, which pads, was not observed under the JSON functions.
    /// </remarks>
    internal static (ScalarFunction? Found, string? Problem) Find(ObjectName name, DatabaseModel model) => model.FindFunction(name) switch
    {
        null => (null, $"there is no function {name} in the project."),
        TableFunction { Body: ClrBody } => (null, $"{name} is a table function, whose value is its rows: declare the column that holds JSON, under \"columns\" as {name}.<column>."),
        TableFunction or InlineFunction => (null, $"{name} is a table function, whose columns hold what its query returns: declare the table column it reads instead."),
        ScalarFunction { Body: not ClrBody } => (null, TSql(name)),
        ScalarFunction scalar when !ColumnDeclarationCheck.IsNvarchar(scalar.Returns, model) =>
            (null, $"{name} returns {scalar.Returns?.ToString() ?? "a type not known"}: a CLR function's JSON can be declared only in nvarchar, the string type a CLR function returns."),
        ScalarFunction scalar => (scalar, null),
        _ => (null, $"there is no function {name} in the project."),
    };

    /// <summary>Why a T-SQL scalar function's value can't be declared, as a clause.</summary>
    internal static string TSql(ObjectName name) =>
        $"{name} is a T-SQL function, whose JSON is inferred from its body: what it returns is in the project, and a declaration could only contradict it.";
}
