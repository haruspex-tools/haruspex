using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>What sends a script to the server, which decides how what follows a <c>GO</c> on its line is read (<see cref="BatchSeparators"/>).</summary>
internal enum ScriptUse
{
    /// <summary>A script of a folder, or a file of queries: sqlcmd, one version or another.</summary>
    Folder,

    /// <summary>A script that a project builds: the build, which reads it with ScriptDom.</summary>
    Project,

    /// <summary>
    /// A project's deployment script: SqlPackage. Its statements only cast doubt on what the project defines, so a batch may run any number of times: none,
    /// or as many as a variable says that the deployment gives (<see cref="SqlcmdVariableReference.Unset"/>).
    /// </summary>
    Deployment,
}
