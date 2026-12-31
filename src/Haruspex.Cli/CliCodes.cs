using Haruspex.Diagnostics;

namespace Haruspex.Cli;

/// <summary>
/// The codes of the problems the command line itself finds (HAR6xxx), each explained on its page in
/// <c>docs/diagnostics</c>: what it was asked to do, and the files it reads and writes.
/// </summary>
internal static class CliCodes
{
    /// <summary>The command line doesn't parse: an unknown option, a missing value.</summary>
    public static DiagnosticCode BadCommandLine { get; } = new(6001, DiagnosticSeverity.Error, "The command line doesn't parse");

    /// <summary>The config file named with <c>--config</c> doesn't exist.</summary>
    public static DiagnosticCode ConfigNotFound { get; } = new(6002, DiagnosticSeverity.Error, "The config file isn't there");

    /// <summary>Neither the command line nor the config file says which folder of SQL files or DACPAC to read.</summary>
    public static DiagnosticCode NoSource { get; } = new(6003, DiagnosticSeverity.Error, "No source is given");

    /// <summary>The folder of SQL files, the project file or the DACPAC named doesn't exist.</summary>
    public static DiagnosticCode SourceNotFound { get; } = new(6004, DiagnosticSeverity.Error, "The source isn't there, or isn't a source");

    /// <summary>
    /// The command line's sources, several, name a project file or a DACPAC, each a whole database of its own: a list names folders
    /// of SQL files only (docs/decisions/0127-a-source-may-be-several-folders.md).
    /// </summary>
    public static DiagnosticCode SourcesNotFolders { get; } = new(6044, DiagnosticSeverity.Error, "Several sources name a project or a package");

    /// <summary>Neither the command line nor the config file says where to write.</summary>
    public static DiagnosticCode NoOut { get; } = new(6005, DiagnosticSeverity.Error, "No output folder is given");

    /// <summary>An <c>--include</c> pattern that isn't well formed.</summary>
    public static DiagnosticCode BadInclude { get; } = new(6006, DiagnosticSeverity.Error, "An --include pattern isn't well formed");

    /// <summary>Nothing is selected: no <c>--include</c>, and no schema of the config file includes anything.</summary>
    public static DiagnosticCode NothingSelected { get; } = new(6007, DiagnosticSeverity.Error, "Nothing is selected");

    /// <summary>The output can't be written: a full disk, a folder that can't be written to.</summary>
    public static DiagnosticCode CannotWrite { get; } = new(6008, DiagnosticSeverity.Error, "The output can't be written");

    /// <summary>
    /// The config file's <c>references</c> beside a source that is a folder of scripts, which has no references to find: they are read
    /// only with a DACPAC or a project file.
    /// </summary>
    public static DiagnosticCode ReferencesUnused { get; } = new(6009, DiagnosticSeverity.Warning, "References with a folder of scripts");

    /// <summary>
    /// The config file's <c>collation</c> beside a DACPAC that records another: the package's is the database's, so it is the
    /// one used.
    /// </summary>
    public static DiagnosticCode CollationOverruled { get; } = new(6010, DiagnosticSeverity.Warning, "A collation the package records otherwise");

    /// <summary><c>check</c> finds no IR, module or both in the output folder, so there is nothing to compare with.</summary>
    public static DiagnosticCode NothingCommitted { get; } = new(6011, DiagnosticSeverity.Error, "Nothing in the output folder to check against");

    /// <summary>The IR in the output folder is of a version this haruspex doesn't read, so no claim can be compared.</summary>
    public static DiagnosticCode CommittedOtherVersion { get; } = new(6012, DiagnosticSeverity.Error, "The IR in the output folder is of another version");

    /// <summary>A file in the output folder can't be read: the IR isn't JSON, or isn't an IR document, or a file can't be read at all.</summary>
    public static DiagnosticCode CommittedUnreadable { get; } = new(6013, DiagnosticSeverity.Error, "A file in the output folder can't be read");

    /// <summary>What the module claims would change: one diagnostic per change, at the procedure.</summary>
    public static DiagnosticCode ClaimChanged { get; } = new(6014, DiagnosticSeverity.Error, "What the module claims would change");

    /// <summary>The module in the output folder isn't what haruspex writes, though the IR claims the same.</summary>
    public static DiagnosticCode ModuleDiffers { get; } = new(6015, DiagnosticSeverity.Error, "The module in the output folder isn't what haruspex writes");

    /// <summary>A selected procedure's result sets are unknown and not declared, which <c>check</c> doesn't pass.</summary>
    public static DiagnosticCode ResultsUnknown { get; } = new(6016, DiagnosticSeverity.Error, "A selected procedure's result sets are unknown");

    /// <summary>The module has unknowns, and the config file's <c>check.unknowns</c> is <c>fail</c>.</summary>
    public static DiagnosticCode UnknownsFail { get; } = new(6017, DiagnosticSeverity.Error, "Unknowns the config file fails");

    /// <summary><c>--all</c> finds no config file below its folder, or the folder isn't there.</summary>
    public static DiagnosticCode NoConfigFound { get; } = new(6018, DiagnosticSeverity.Error, "No config file below the folder");

    /// <summary>
    /// Options that can't go together: <c>--verbose</c> and <c>--quiet</c>; <c>--all</c> and <c>--config</c>; and a source, <c>--include</c> or <c>--out</c>, which are for one
    /// module, with several.
    /// </summary>
    public static DiagnosticCode OptionsApart { get; } = new(6019, DiagnosticSeverity.Error, "Options that can't go together");

    /// <summary>Two modules of one run write to the same output folder.</summary>
    public static DiagnosticCode SharedOut { get; } = new(6020, DiagnosticSeverity.Error, "Two modules write to one folder");

    /// <summary><c>init</c> finds a config file already in the working directory, which it doesn't write over.</summary>
    public static DiagnosticCode ConfigExists { get; } = new(6021, DiagnosticSeverity.Error, "A config file is already there");

    /// <summary><c>init</c> finds no project file, DACPAC or <c>.sql</c> file near the working directory.</summary>
    public static DiagnosticCode NoSourceFound { get; } = new(6022, DiagnosticSeverity.Error, "No database is found to read");

    /// <summary><c>init</c> finds more than one project file, or more than one DACPAC, and can't tell which is the application's.</summary>
    public static DiagnosticCode SourceAmbiguous { get; } = new(6023, DiagnosticSeverity.Error, "More than one database to read");

    /// <summary>The config file acknowledges a code that can't be acknowledged: an error, or a warning that names no subject.</summary>
    public static DiagnosticCode NotAcknowledgeable { get; } = new(6024, DiagnosticSeverity.Error, "A code that can't be acknowledged");

    /// <summary>An entry of the config file's <c>acknowledge</c> that matched no warning in the run.</summary>
    public static DiagnosticCode AcknowledgesNothing { get; } = new(6025, DiagnosticSeverity.Warning, "An acknowledgement that matches no warning");

    /// <summary>
    /// A change the application already running, built against the baseline, would fail on: a value its schemas refuse, or a call
    /// the procedure refuses. One diagnostic per change, at the procedure.
    /// </summary>
    public static DiagnosticCode BaselineRefused { get; } = new(6026, DiagnosticSeverity.Error, "A change the running application would fail on");

    /// <summary>A change the application already running sets aside: a key or a result set it doesn't know, a parameter with a default it doesn't send.</summary>
    public static DiagnosticCode BaselineIgnored { get; } = new(6027, DiagnosticSeverity.Warning, "A change the running application ignores");

    /// <summary>
    /// A parameter's JSON content that check doesn't refuse: a key the procedure no longer reads, which it sets aside, or a place
    /// where it can't be shown either way that the procedure takes what the application already running may send.
    /// </summary>
    public static DiagnosticCode BaselineContentNotRefused { get; } = new(6049, DiagnosticSeverity.Warning, "JSON a parameter's procedure sets aside or may not take");

    /// <summary>
    /// The config file's <c>compatibilityLevel</c> beside a DACPAC or a project file that gives another: the package's or the
    /// project's is the one used.
    /// </summary>
    public static DiagnosticCode CompatibilityLevelOverruled { get; } = new(6050, DiagnosticSeverity.Warning, "A compatibility level the package records otherwise");

    /// <summary>A procedure's function returns another shape than it did for the baseline, so its callers change when next built.</summary>
    public static DiagnosticCode ReturnShapeChanged { get; } = new(6028, DiagnosticSeverity.Warning, "A function's return shape changes");

    /// <summary>The baseline the command line or the config file names isn't there.</summary>
    public static DiagnosticCode BaselineNotFound { get; } = new(6029, DiagnosticSeverity.Error, "The baseline isn't there");

    /// <summary>The baseline is an IR file of another version, or can't be read.</summary>
    public static DiagnosticCode BaselineUnreadable { get; } = new(6030, DiagnosticSeverity.Error, "The baseline can't be read");

    /// <summary>A query file whose text, as the application already running sends it, the baseline doesn't hold, so what it returns isn't checked.</summary>
    public static DiagnosticCode QueryTextUnchecked { get; } = new(6031, DiagnosticSeverity.Warning, "A query file's sent text isn't checked");

    /// <summary><c>--fit-only</c> with no baseline given, on the command line or in the config file.</summary>
    public static DiagnosticCode FitWithoutBaseline { get; } = new(6032, DiagnosticSeverity.Error, "--fit-only without a baseline");

    /// <summary>
    /// A change between the baseline and the module's database that no one function bridges: a new required parameter, one removed
    /// that the baseline requires, types with nothing in common, a result read another way. The module leaves the procedure out,
    /// is written for the rest, and the run fails.
    /// </summary>
    public static DiagnosticCode Unbridgeable { get; } = new(6033, DiagnosticSeverity.Error, "A change no one function bridges");

    /// <summary>A key gone and another appeared in the same type between the baseline and the module's database: perhaps a rename.</summary>
    public static DiagnosticCode PossibleRename { get; } = new(6034, DiagnosticSeverity.Warning, "A key that may have been renamed");

    /// <summary>A procedure only the baseline or only the module's database has, which the module leaves out.</summary>
    public static DiagnosticCode InOneDatabase { get; } = new(6035, DiagnosticSeverity.Warning, "A procedure in only one of the two databases");

    /// <summary>
    /// Results or claims declared of them that the combined module can't keep: only the baseline's results can't be listed, or the
    /// baseline's value at a claim's place is wider than the claim. Either way the baseline's procedure can't take the claim, or it
    /// is an IR file written before it; and where nothing is declared, the results the release lists can't be listed in the
    /// module. So are the types of a procedure's parameters, where a script changes the procedure in only one of the two databases. Said so
    /// that none is dropped silently.
    /// </summary>
    public static DiagnosticCode ClaimsOutOfEffect { get; } = new(6048, DiagnosticSeverity.Warning, "Results, types or claims that don't hold of both databases");

    /// <summary>A combined IR given as the database to combine with, which describes an application, not a database.</summary>
    public static DiagnosticCode BaselineCombined { get; } = new(6036, DiagnosticSeverity.Error, "A combined IR given as a database");

    /// <summary><c>explain</c> has no IR to read: none named, none in the config file's output folder, or one it can't read.</summary>
    public static DiagnosticCode ExplainNoIr { get; } = new(6037, DiagnosticSeverity.Error, "No IR to explain");

    /// <summary><c>explain</c> answers from the IR <c>--ir</c> names, but the config file, which says where the SQL is, can't be used.</summary>
    public static DiagnosticCode ExplainNoSql { get; } = new(6051, DiagnosticSeverity.Warning, "No SQL to show beside an explanation");

    /// <summary>What <c>explain</c> is asked about isn't in the IR: no such object or type, field or parameter.</summary>
    public static DiagnosticCode ExplainNotFound { get; } = new(6038, DiagnosticSeverity.Error, "Nothing of that name to explain");

    /// <summary>
    /// The list of the files the last run of <c>generate</c> wrote can't be read, so this run removes none of them and writes the
    /// list anew.
    /// </summary>
    public static DiagnosticCode ListUnreadable { get; } = new(6039, DiagnosticSeverity.Warning, "The list of files written can't be read");

    /// <summary>
    /// An entry of the list of files written that could name a file outside the output folder: absolute, climbing out, or reached
    /// through a symbolic link. It is never removed.
    /// </summary>
    public static DiagnosticCode ListedOutside { get; } = new(6040, DiagnosticSeverity.Warning, "A listed path generate doesn't remove");

    /// <summary>A file the last run wrote and this one doesn't, which can't be removed; it stays on the list.</summary>
    public static DiagnosticCode CannotRemove { get; } = new(6041, DiagnosticSeverity.Warning, "A file no longer written can't be removed");

    /// <summary><c>check</c> finds a file the last run of <c>generate</c> wrote that it would no longer write, and would remove.</summary>
    public static DiagnosticCode NoLongerWritten { get; } = new(6042, DiagnosticSeverity.Error, "A file generate would remove");

    /// <summary>
    /// The baseline is an IR file whose claims are those of another build of haruspex than the one that runs, or of a build it
    /// doesn't name: a fix made since may have withdrawn a claim it holds.
    /// </summary>
    public static DiagnosticCode BaselineOtherBuild { get; } = new(6043, DiagnosticSeverity.Warning, "A baseline whose claims are another build's");

    /// <summary>
    /// A file haruspex was about to write doesn't conform to its own schema, or the check couldn't finish, so it isn't written: a
    /// fault in haruspex, whose exit code is 3 (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md).
    /// </summary>
    public static DiagnosticCode NotConformant { get; } = new(6045, DiagnosticSeverity.Error, "A file haruspex would write breaks its schema");

    /// <summary>
    /// A command, an option or an environment variable still read under a name it has replaced (<see cref="Config.Deprecations"/>):
    /// it works as the new name does, and the warning names the new name and the version that removes the old one. It never fails
    /// a run.
    /// </summary>
    public static DiagnosticCode DeprecatedName { get; } = new(6047, DiagnosticSeverity.Warning, "A deprecated name on the command line");

    /// <summary>
    /// The codes with which a run fails though the command line and the config file may be right, so the exit code is 1, not 2:
    /// what <c>check</c> found differs from the files in the output folder, or can't be compared with it, or is incomplete; the
    /// application already running would fail on it; a change can't be bridged; or the baseline can't be read or is combined.
    /// </summary>
    public static IReadOnlySet<DiagnosticCode> CheckFailures { get; } = new HashSet<DiagnosticCode>
    {
        NothingCommitted, CommittedOtherVersion, CommittedUnreadable, ClaimChanged, ModuleDiffers, NoLongerWritten, ResultsUnknown, UnknownsFail, BaselineRefused, BaselineUnreadable,
        Unbridgeable, BaselineCombined,
    };
}
