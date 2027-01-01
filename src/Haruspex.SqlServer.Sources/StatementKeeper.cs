using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>Collects a <see cref="KeptSource"/>, for a read that is asked for it.</summary>
/// <param name="own">The package read, whose objects are the source's own; null for a folder or a project.</param>
internal sealed class StatementKeeper(string? own = null)
{
    /// <summary>The variable that a deployment gives the name of the database it deploys to.</summary>
    private const string DatabaseName = "DatabaseName";

    private readonly List<KeptStatement> statements = [];
    private readonly List<Module> definitions = [];
    private readonly List<KeptStatement> modules = [];
    private readonly List<UnkeptElement> notRead = [];
    private readonly List<OtherObject> others = [];
    private readonly List<string> references = [];
    private bool setsDatabaseName;

    /// <summary>Whether the source is a project, whose deployment gives <c>$(DatabaseName)</c>.</summary>
    public bool IsProject { get; set; }

    /// <summary>What was kept.</summary>
    public KeptSource Kept => new([.. statements], [.. notRead]) { Definitions = [.. definitions], Modules = [.. modules], Others = [.. others], References = [.. references], NamesItsDatabase = IsProject && !setsDatabaseName };

    /// <summary>Keeps a statement of a script's batch, or of a package's element.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="file">Its file.</param>
    /// <param name="isDeployed">Whether it is in a deployment script.</param>
    /// <param name="isElement">Whether it says what an element of a package is, and no script has it.</param>
    public void Add(TSqlStatement statement, string file, bool isDeployed = false, bool isElement = false)
    {
        if (statement is ProcedureStatementBody or FunctionStatementBody or ViewStatementBody or TriggerStatementBody)
            modules.Add(Alone());
        switch (statement)
        {
            case ProcedureStatementBody procedure:
                if (OtherNumber.Of(procedure, file) is null)
                    definitions.Add(ModuleReader.Procedure(procedure, file));
                return;
            case FunctionStatementBody function:
                definitions.Add(ModuleReader.Function(function, file));
                return;
            case ViewStatementBody view:
                definitions.Add(ModuleReader.View(view, file));
                return;
            case TriggerStatementBody:
                // The model holds every one.
                return;
        }

        var kept = Alone();
        statements.Add(kept);
        (SchemaObjectName Name, OtherObjectKind Kind)? other = statement switch
        {
            CreateAggregateStatement aggregate => (aggregate.Name, OtherObjectKind.Aggregate),
            CreateQueueStatement queue => (queue.Name, OtherObjectKind.Queue),
            CreateRuleStatement rule => (rule.Name, OtherObjectKind.Rule),
            CreateDefaultStatement given => (given.Name, OtherObjectKind.Default),
            CreateSecurityPolicyStatement policy => (policy.Name, OtherObjectKind.SecurityPolicy),
            _ => null,
        };
        if (!isDeployed && other is { } made)
            others.Add(new OtherObject(SyntaxReader.Name(made.Name), kept.Span, made.Kind));

        KeptStatement Alone()
        {
            var alone = new StatementList { ScriptTokenStream = statement.ScriptTokenStream, FirstTokenIndex = statement.FirstTokenIndex, LastTokenIndex = statement.LastTokenIndex };
            alone.Statements.Add(statement);
            return new KeptStatement(SyntaxReader.Span(file, statement), alone, isDeployed) { IsElement = isElement };
        }
    }

    /// <summary>Records an element that no statement can be given for.</summary>
    /// <param name="type">Its type.</param>
    /// <param name="at">Where it is.</param>
    public void Miss(string type, SourceLocation at) => notRead.Add(new UnkeptElement(type, at));

    /// <summary>Records a script or a package of the same database that the source only refers to.</summary>
    /// <param name="file">The script or package, as a location names it.</param>
    public void Refer(string file)
    {
        if (file != own)
            references.Add(file);
    }

    /// <summary>Records what a script leaves of sqlcmd's variables, for one that gives <c>$(DatabaseName)</c> another meaning.</summary>
    /// <param name="values">The variables set.</param>
    public void Variables(Dictionary<string, string> values) => setsDatabaseName |= values.ContainsKey(DatabaseName);
}
