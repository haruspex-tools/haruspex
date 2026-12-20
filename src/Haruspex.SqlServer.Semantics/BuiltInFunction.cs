namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// One of SQL Server's built-in functions, in one form (<c>COUNT</c> as an aggregate and over a window are two): its name and
/// its stable code. The catalogue is <see cref="BuiltInFunctions"/>, and no other can be made.
/// </summary>
/// <remarks>
/// <b>The code</b> is the function's form and name, <c>window.count</c>, which SQL Server doesn't change, so that explaining a
/// value can cite it and a link to it lasts. A code is never changed or reused: <c>BuiltInFunctionsTests</c> holds the list as a
/// snapshot, so a change to one shows, and checks no two entries share one.
/// </remarks>
public sealed class BuiltInFunction
{
    internal BuiltInFunction(string name, FunctionForm form, int? keywordArgument = null)
    {
        Name = name;
        Form = form;
        KeywordArgument = keywordArgument;
        Code = form switch
        {
            FunctionForm.Scalar => "scalar.",
            FunctionForm.Aggregate => "aggregate.",
            FunctionForm.Window => "window.",
            _ => "rowset.",
        } + name;
    }

    /// <summary>Its name in lower case: <c>datediff</c>.</summary>
    public string Name { get; }

    /// <summary>How it is called.</summary>
    public FunctionForm Form { get; }

    /// <summary>
    /// Which of its arguments, counted from 0, is a keyword that ScriptDom parses as a column's name: the kind <c>ISJSON</c> tests
    /// for, <c>ARRAY</c>, <c>OBJECT</c>, <c>SCALAR</c> or <c>VALUE</c> (1). No table has such a column, and SQL Server binds none.
    /// Null where no argument is one. A date part (<c>DATEADD(day, …)</c>) is not marked: ScriptDom parses it as an identifier,
    /// not a column.
    /// </summary>
    public int? KeywordArgument { get; }

    /// <summary>Its stable code, <c>scalar.datediff</c>.</summary>
    public string Code { get; }

    /// <summary>Its code.</summary>
    public override string ToString() => Code;
}
