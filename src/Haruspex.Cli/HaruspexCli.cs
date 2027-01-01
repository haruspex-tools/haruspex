using System.CommandLine;
using System.Runtime.ExceptionServices;
using Haruspex.Cli.Output;
using Haruspex.Config;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.Cli;

/// <summary>The <c>haruspex</c> command line. Results go to standard output, errors to standard error.</summary>
internal static class HaruspexCli
{
    /// <summary>Exit codes, fixed so scripts and CI can rely on them.</summary>
    internal static class ExitCodes
    {
        public const int Success = 0;

        /// <summary>The input has errors (SQL that does not parse), or the output could not be written.</summary>
        public const int Failed = 1;

        /// <summary>
        /// The command line or the config file is wrong: a missing option, a bad pattern, a pattern that matches nothing,
        /// an override whose path doesn't exist, generated names that clash.
        /// </summary>
        public const int Usage = 2;

        /// <summary>A fault in haruspex itself.</summary>
        public const int Internal = 3;

        /// <summary>
        /// Each exit code with what it means, as <c>--help</c> says it: the one list the help and the surface snapshot read. A code's
        /// meaning never changes, so none is ever deprecated (docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md).
        /// </summary>
        public static IReadOnlyList<(int Code, string Meaning)> Meanings { get; } =
        [
            (Success, "success"),
            (Failed, "failed (errors in the input, or a check that fails)"),
            (Usage, "a usage error"),
            (Internal, "a fault in haruspex"),
        ];
    }

    public const string IrFileName = "haruspex.ir.json";
    public const string ZodFileName = "haruspex.zod.ts";
    public const string ValibotFileName = "haruspex.valibot.ts";

    /// <summary>The name of the module of plain types' file: the types the Zod module exports, and nothing that checks a value.</summary>
    public const string TypesFileName = "haruspex.types.ts";
    public const string JsonSchemaFileName = "haruspex.jsonschema.json";

    /// <summary>
    /// The name of the database module's functions file, written beside the Zod or Valibot module, whose schemas it imports by the
    /// specifier <see cref="ZodModuleSpecifier"/> or <see cref="ValibotModuleSpecifier"/>.
    /// </summary>
    public const string MssqlFileName = "haruspex.mssql.ts";

    /// <summary>The name of the mapping helper's file, written beside the schema module, whose types its mappers account for.</summary>
    public const string MappingFileName = "haruspex.mapping.ts";

    /// <summary>
    /// How the functions file imports the Zod module beside it: with the <c>.js</c> of the file it compiles to, which an ECMAScript
    /// module needs and TypeScript maps to the <c>.ts</c> under every module resolution (<c>nodenext</c>, <c>node16</c> and
    /// <c>bundler</c>), as bundlers do; an import without an extension resolves under a bundler only.
    /// </summary>
    public const string ZodModuleSpecifier = "./haruspex.zod.js";

    /// <summary>How the functions file imports the Valibot module beside it, as <see cref="ZodModuleSpecifier"/> the Zod module.</summary>
    public const string ValibotModuleSpecifier = "./haruspex.valibot.js";

    /// <summary>Runs the command in the process's own console, from its working directory.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error) =>
        Run(args, output, error, Directory.GetCurrentDirectory(), Terminal.FromConsole());

    /// <summary>
    /// Runs the command as if from <paramref name="workingDirectory"/>, where relative paths start and the config file is looked
    /// for, in <paramref name="terminal"/>: by default neither stream a terminal and no variable set (<see cref="Terminal.Plain"/>).
    /// </summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error, string workingDirectory, Terminal? terminal = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        // The new thread has this one's culture and async locals, as every thread started has. A fault that RunHere doesn't turn into a
        // message is thrown again here, as it would be without the thread.
        var code = 0;
        ExceptionDispatchInfo? fault = null;
        var thread = new Thread(
            () =>
            {
#pragma warning disable CA1031 // Any exception that left a thread would end the process: each is handed back to the caller.
                try
                {
                    code = RunHere(args, output, error, workingDirectory, terminal);
                }
                catch (Exception e)
                {
                    fault = ExceptionDispatchInfo.Capture(e);
                }
#pragma warning restore CA1031
            },
            StackBytes);
        thread.Start();
        thread.Join();
        fault?.Throw();
        return code;
    }

    /// <summary>
    /// The stack every run has, on every system: SQL is read by calls inside calls, and a stack that overflows ends the process with no message. The system's own differs, 1.5 MB on Windows and usually 8 MB elsewhere.
    /// It holds <see cref="SqlDepth.Most"/> levels of SQL, and deeper SQL is refused before it is read (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md). It is address space: memory is used as the
    /// stack grows into it.
    /// </summary>
    internal const int StackBytes = 256 * 1024 * 1024;

    private static int RunHere(string[] args, TextWriter output, TextWriter error, string workingDirectory, Terminal? terminal)
    {

        // LF on every platform, as in every file haruspex writes, so a run prints the same bytes on Windows as elsewhere and a CI
        // log or a test compares them as they are.
        output.NewLine = "\n";
        error.NewLine = "\n";

        // An old variable is read under its new name before anything reads the environment (CommandLineDeprecations).
        var (settled, variables) = CommandLineDeprecations.Environment(terminal ?? Terminal.Plain);
        var streams = new Streams(output, error, workingDirectory, settled);
        var root = Build(streams);

        // The version is the terminal's, as everything else the command says about where it runs: the binary's own version
        // (Terminal.ToolVersion), which is its npm packages', and not the entry assembly's, which in a test is the test's.
        foreach (var option in root.Options.OfType<VersionOption>())
            option.Action = new PrintVersion(output, settled.Version);

        // An old command or option is parsed as an alias of its new name, then taken off, so --help never shows it.
        CommandLineDeprecations.Alias(root, settled.Deprecations);
        // No response files: an argument starting with @ is a parameter's name to explain (@order_id), never a file to read.
        var parsed = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        var (renamed, both) = CommandLineDeprecations.Found(parsed, settled.Deprecations);
        CommandLineDeprecations.RemoveAliases(root, settled.Deprecations);

        // System.CommandLine exits with 1 on a parse error; usage errors are 2 here, and 1 is kept for failures.
        var unknown = MistypedCommand.In(parsed) is { } mistyped ? [mistyped] : UnknownOptions.In(parsed);
        if (unknown.Count > 0 || parsed.Errors.Count > 0 || both.Count > 0)
        {
            // A command haruspex doesn't have is named alone: what follows it was written for the command that was meant.
            // An option haruspex doesn't know is named alone too: what follows it is most likely its value, which the parser reports
            // as an argument too many, so naming that as well would point at the wrong token. So is an option under both its names:
            // the parser takes the two as one option given twice, and its error would point at the wrong fault.
            foreach (var message in unknown.Count > 0 ? unknown : both.Count > 0 ? [] : parsed.Errors.Select(e => e.Message))
                error.WriteLine(CliCodes.BadCommandLine.At(null, message));
            foreach (var twice in both)
                error.WriteLine(twice);
            error.WriteLine("Run 'haruspex --help' for usage.");
            return ExitCodes.Usage;
        }

        streams.Warnings.AddRange(variables);
        streams.Warnings.AddRange(renamed);

        // generate and check put the warnings in their report, in its format; init, explain and graph write them first, as text. So do
        // --help and --version, which run no command's own action.
        if (parsed.Action != parsed.CommandResult.Command.Action || parsed.CommandResult.Command is RootCommand)
            streams.WriteWarnings();

        try
        {
            return parsed.Invoke(new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false });
        }
        catch (InsufficientExecutionStackException)
        {
            // Its trace has a line for every call on the stack.
            error.WriteLine($"haruspex: internal error: the objects of the source use each other in a chain too deep to read, which wasn't found before they were read. The limit is haruspex's own ({SourceCodes.TooDeep}).");
            return ExitCodes.Internal;
        }
#pragma warning disable CA1031 // The last line of defence: any fault that can be caught becomes a message and a distinct exit code. A stack that overflows can't be (StackBytes).
        catch (Exception e)
#pragma warning restore CA1031
        {
            error.WriteLine($"haruspex: internal error: {CrashReport.Of(e)}");
            return ExitCodes.Internal;
        }
    }

    /// <summary>The command line's tree: every command, option and argument, with its action.</summary>
    internal static RootCommand Build(TextWriter output, TextWriter error, string workingDirectory, Terminal terminal) =>
        Build(new Streams(output, error, workingDirectory, terminal));

    private static RootCommand Build(Streams streams) =>
        WithoutDirectives(new($$"""
            haruspex types the results of SQL Server procedures and query files for TypeScript, from the database's own files.

            Examples:
              haruspex init                                          write a starter haruspex.json
              haruspex generate                                      write the module, and say what changed
              haruspex generate db --include 'sales.*' --out src/db  without a config file
              haruspex check --all                                   in CI: fail if a module in its output folder would change
              haruspex generate --baseline release/Shop.dacpac       types that work before and after the change is deployed
              haruspex check --baseline release/Shop.dacpac          fail if the application already running would break
              haruspex explain shop.order_summary last_shipped       why a field is what it is, from the committed IR

            Exit codes: {{string.Join(", ", ExitCodes.Meanings.Select(m => $"{m.Code} {m.Meaning}"))}}.
            More: {{HaruspexSite.Docs}}command-line
            """)
        {
            InitCommand(streams),
            Module(
                "generate",
                "Infer the shapes, write the module to the output folder, and say what changed since the last run.",
                CommandName.Generate,
                Generate.Run,
                streams),
            Module(
                "check",
                "Infer as generate does, write nothing, and fail (exit code 1) if the module in the output folder would change, or if what a selected procedure returns is unknown and not declared.",
                CommandName.Check,
                Check.Run,
                streams),
            ExplainCommand(streams),
            GraphCommand(streams),
        });

    /// <summary>
    /// <paramref name="root"/> without System.CommandLine's directives (<c>[suggest]</c>): a shell's completion script would depend on
    /// one, and haruspex promises none. Without them, <c>[suggest]</c> is an argument like any other.
    /// </summary>
    private static RootCommand WithoutDirectives(RootCommand root)
    {
        root.Directives.Clear();
        return root;
    }

    /// <summary><c>haruspex explain</c>, which says why a field is what it is, from the committed IR.</summary>
    private static Command ExplainCommand(Streams streams)
    {
        var target = new Argument<string>("object")
        {
            Description = "The procedure (schema.name), the query file (its path) or a generated type's name.",
        };
        var field = new Argument<string?>("field")
        {
            Description = "A field's path (lines[].qty; a named set's first: summary.total; or by place: #2.total), or a parameter (@order_id). Without it, every field that differs from what its columns declare.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var ir = new Option<string?>("--ir")
        {
            Description = $"The IR file to read; by default, {IrFileName} in the config file's output folder.",
            HelpName = "file",
        };
        var config = new Option<string?>("--config", "-c")
        {
            Description = $"The config file; by default, {HaruspexConfig.FileName} here or in the nearest folder above.",
            HelpName = "file",
        };
        var json = new Option<bool>("--json")
        {
            Description = "Write one JSON document for tools (version 1).",
        };
        var explain = new Command("explain", "Say why a field is what it is: the columns it is read from and each rule that acted on it, from the committed IR.")
        {
            target,
            field,
            ir,
            config,
            json,
        };
        explain.SetAction(parsed => streams.WriteWarnings(() => Explain.Run(
            parsed.GetRequiredValue(target),
            parsed.GetValue(field),
            parsed.GetValue(ir),
            parsed.GetValue(config),
            parsed.GetValue(json),
            streams.Output,
            streams.Error,
            streams.WorkingDirectory,
            streams.Terminal)));
        return explain;
    }

    /// <summary><c>haruspex graph</c>, which says what each object of the database uses.</summary>
    private static Command GraphCommand(Streams streams)
    {
        var source = new Argument<string[]>("source")
        {
            Description = "A folder of .sql files, a .sqlproj or a .dacpac; or several folders of .sql files, read as one database. Overrides \"source\" in the config file.",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var config = new Option<string?>("--config", "-c")
        {
            Description = $"The config file, whose query files are read too; by default, {HaruspexConfig.FileName} here or in the nearest folder above.",
            HelpName = "file",
        };
        var json = new Option<bool>("--json")
        {
            Description = "Write the whole graph as one JSON document for tools (version 1).",
        };
        var quiet = new Option<bool>("--quiet", "-q")
        {
            Description = "Print errors only, and with --json the document.",
        };
        var colour = ColourOption();
        var graph = new Command("graph", "Say what each object, script and query file reads, writes, runs and names, and what of that can't be told, from the source alone. Its output may change until haruspex 1.0.")
        {
            source,
            config,
            json,
            quiet,
            colour,
        };
        graph.SetAction(parsed => streams.WriteWarnings(() => Graph.Run(
            new RunRequest([.. parsed.GetValue(source) ?? []], parsed.GetValue(config), [], null, streams.WorkingDirectory)
            {
                Build = streams.Terminal.Build,
                Deprecations = streams.Terminal.Deprecations,
                ReadsDocuments = false,
            },
            parsed.GetValue(json),
            OutputSettings.Settle(parsed.GetValue(quiet) ? OutputDetail.Quiet : OutputDetail.Normal, Colour(parsed.GetValue(colour)), streams.Terminal),
            streams.Output,
            streams.Error,
            streams.Terminal)));
        return graph;
    }

    /// <summary><c>--color</c>, which each command that styles its output takes.</summary>
    private static Option<string> ColourOption()
    {
        var colour = new Option<string>("--color")
        {
            Description = "Colour on a terminal (auto, unless NO_COLOR is set), always or never.",
            DefaultValueFactory = _ => "auto",
        };
        colour.AcceptOnlyFromAmong("auto", "always", "never");
        return colour;
    }

    /// <summary><c>haruspex init</c>, which writes a starter config file.</summary>
    private static Command InitCommand(Streams streams)
    {
        var source = new Argument<string?>("source")
        {
            Description = "The .sqlproj, .dacpac or folder of .sql files to read. By default, the one found below the working directory.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var init = new Command("init", "Find the database's files below here and write a starter haruspex.json. Never writes over one.")
        {
            source,
        };
        init.SetAction(parsed => streams.WriteWarnings(() => Init.Run(parsed.GetValue(source), streams.Output, streams.Error, streams.WorkingDirectory, streams.Terminal)));
        return init;
    }

    /// <summary>Writes the run's report in <paramref name="format"/>.</summary>
    /// <returns>
    /// The run's exit code; 3 instead when the report can't be written because it would break its own schema, which standard error
    /// then says.
    /// </returns>
    private static int Report(RunReport report, OutputFormat format, OutputSettings settings, Streams streams)
    {
        // In GitHub Actions, files are named from the repository's root, which is how GitHub finds them; the run may be in a
        // folder below it.
        var root = streams.Terminal.Variable("GITHUB_WORKSPACE") ?? streams.WorkingDirectory;
        switch (format)
        {
            case OutputFormat.Json:
                if (new JsonReport(streams.WorkingDirectory, SchemaAddress.Of(SchemaAddress.Report, streams.Terminal), streams.Terminal.Schemas).Write(report, streams.Output) is { } refused)
                {
                    streams.Error.WriteLine(refused);
                    return ExitCodes.Internal;
                }

                break;
            case OutputFormat.Sarif:
                new SarifReport(root, streams.Terminal.Version).Write(report, streams.Output);
                break;
            case OutputFormat.GitHub:
                new TextReport(settings.Detail, settings.Output, settings.Error, streams.WorkingDirectory).Write(report, streams.Output, streams.Error);
                new GitHubAnnotations(root, settings.Detail).Write(report, streams.Output);
                break;
            case OutputFormat.Text:
                new TextReport(settings.Detail, settings.Output, settings.Error, streams.WorkingDirectory).Write(report, streams.Output, streams.Error);
                break;
        }

        return report.ExitCode;
    }

    /// <summary>What <c>--format</c> names; when it names none, annotations in GitHub Actions and text anywhere else.</summary>
    private static OutputFormat Format(string? named, Terminal terminal) => named switch
    {
        "json" => OutputFormat.Json,
        "sarif" => OutputFormat.Sarif,
        "github" => OutputFormat.GitHub,
        "text" => OutputFormat.Text,
        _ => terminal.Variable("GITHUB_ACTIONS") == "true" ? OutputFormat.GitHub : OutputFormat.Text,
    };

    /// <summary>What the colour option names.</summary>
    private static ColourChoice Colour(string? named) => named switch
    {
        "always" => ColourChoice.Always,
        "never" => ColourChoice.Never,
        _ => ColourChoice.Auto,
    };

    /// <summary><c>--version</c>: the version, alone on a line.</summary>
    private sealed class PrintVersion(TextWriter output, string version) : System.CommandLine.Invocation.SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            output.WriteLine(version);
            return ExitCodes.Success;
        }
    }

    /// <summary>Where a command writes, where it runs from, and what it knows of the terminal.</summary>
    private sealed class Streams(TextWriter output, TextWriter error, string workingDirectory, Terminal terminal)
    {
        public TextWriter Output { get; } = output;

        public TextWriter Error { get; } = error;

        public string WorkingDirectory { get; } = workingDirectory;

        public Terminal Terminal { get; } = terminal;

        /// <summary>The warnings about the command line and the environment (HAR6047), found once it is parsed.</summary>
        public List<Diagnostic> Warnings { get; } = [];

        /// <summary>Writes the warnings to standard error, as text: for a command whose output has no report to hold them.</summary>
        public void WriteWarnings()
        {
            foreach (var warning in Warnings)
                Error.WriteLine(warning);
        }

        /// <summary>Writes the warnings, then runs <paramref name="run"/>.</summary>
        public int WriteWarnings(Func<int> run)
        {
            WriteWarnings();
            return run();
        }
    }

    /// <summary>A command that makes a module from a project: <c>generate</c> and <c>check</c> take the same arguments.</summary>
    /// <remarks>Each takes <c>--baseline</c>, and <c>check</c> <c>--fit-only</c> too.</remarks>
    private static Command Module(string name, string description, CommandName command, Func<RunRequest, Progress, ModuleReport> run, Streams streams)
    {
        var workingDirectory = streams.WorkingDirectory;
        var directory = new Argument<string[]>("source")
        {
            Description = "A folder of .sql files, a .sqlproj or a .dacpac; or several folders of .sql files, read as one database. Overrides \"source\" in the config file.",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var config = new Option<string[]>("--config", "-c")
        {
            Description = $"The config file; by default, {HaruspexConfig.FileName} here or in the nearest folder above. Repeat for more modules.",
            HelpName = "file",
            Arity = ArgumentArity.OneOrMore,
        };
        var all = new Option<string?>("--all", "-a")
        {
            Description = $"Every {HaruspexConfig.FileName} below the folder (by default, the working directory), each a module.",
            HelpName = "folder",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var include = new Option<string[]>("--include", "-i")
        {
            Description = "Procedures to type, as schema.name, with * and ? as wildcards. Repeat for more. Overrides the config file's.",
            HelpName = "pattern",
            Arity = ArgumentArity.OneOrMore,
        };
        var outDirectory = new Option<string?>("--out", "-o")
        {
            Description = "The output folder. Overrides \"out\" in the config file.",
            HelpName = "folder",
        };

        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "Also list every note: each unknown, by procedure.",
        };
        var quiet = new Option<bool>("--quiet", "-q")
        {
            Description = "Print errors only.",
        };
        var colour = ColourOption();
        var format = new Option<string?>("--format")
        {
            Description = "text; json for tools; sarif for code scanning; github, the default in GitHub Actions, for annotations.",
        };
        format.AcceptOnlyFromAmong("text", "json", "sarif", "github");

        var baseline = new Option<string?>("--baseline", "-b")
        {
            Description = command == CommandName.Check
                ? "What the application already running was built against: a folder of .sql files, a .sqlproj, a .dacpac or an IR file. Fails on what it would refuse. Overrides \"baseline\" in the config file."
                : "The database before the change: a folder of .sql files, a .sqlproj, a .dacpac or an IR file. Writes types that work against both. Overrides \"baseline\" in the config file.",
            HelpName = "source",
        };

        var fitOnly = new Option<bool>("--fit-only")
        {
            Description = "With a baseline: judge only whether the module fits it, without comparing with the output folder, as a database's pipeline does.",
        };

        var made = new Command(name, description)
        {
            directory,
            config,
            all,
            include,
            outDirectory,
            verbose,
            quiet,
            colour,
            format,
        };
        made.Options.Add(baseline);
        if (command == CommandName.Check)
            made.Options.Add(fitOnly);

        made.SetAction(parsed =>
        {
            var request = new ModulesRequest(
                [.. parsed.GetValue(directory) ?? []],
                [.. parsed.GetValue(config) ?? []],
                parsed.GetResult(all) is null ? null : parsed.GetValue(all) ?? "",
                [.. parsed.GetValue(include) ?? []],
                parsed.GetValue(outDirectory),
                workingDirectory)
            {
                Baseline = parsed.GetValue(baseline),
                Build = streams.Terminal.Build,
                Schemas = streams.Terminal.Schemas,
                Deprecations = streams.Terminal.Deprecations,
                FitOnly = command == CommandName.Check && parsed.GetValue(fitOnly),
                Verbose = parsed.GetValue(verbose),
                Quiet = parsed.GetValue(quiet),
                Warnings = [.. streams.Warnings],
            };
            var detail = parsed.GetValue(quiet) ? OutputDetail.Quiet : parsed.GetValue(verbose) ? OutputDetail.Verbose : OutputDetail.Normal;
            var settings = OutputSettings.Settle(detail, Colour(parsed.GetValue(colour)), streams.Terminal);
            RunReport report;
            using (var progress = Progress.On(streams.Error, settings, streams.Terminal))
                report = ModuleSet.Run(command, request, module => run(module, progress));
            return Report(report, Format(parsed.GetValue(format), streams.Terminal), settings, streams);
        });
        return made;
    }
}
