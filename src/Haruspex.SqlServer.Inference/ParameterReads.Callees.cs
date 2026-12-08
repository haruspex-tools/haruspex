using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A parameter passed whole to a procedure or function of the project (6n-b): the callee's reads of it are reads of the caller's,
/// so the caller takes what the callee keeps, and what it fails on where the call is certain to run. Observed in
/// <c>CalleeReadObservationTests</c>: a parameter passed whole reaches the callee unchanged, and a callee's strict read fails the
/// caller only where the call runs and the read runs inside it. Why: decision 0181, as 6n-b amended it.
/// </summary>
internal static partial class ParameterReads
{
    /// <summary>
    /// What each routine of a document reads of its parameters, read once and kept: a caller copies its callee's, so the callee is
    /// read first, whatever order the procedures are typed in.
    /// </summary>
    /// <param name="model">The model the routines are in.</param>
    /// <param name="declared">Whether a parameter's JSON is declared (0143), which is never inferred, nor taken by a caller.</param>
    internal sealed class Contents(DatabaseModel model, Func<Parameter, bool> declared)
    {
        private readonly Dictionary<ObjectName, Dictionary<LocalName, Outcome>> read = [];
        private readonly HashSet<ObjectName> reading = [];

        public DatabaseModel Model => model;

        /// <summary>What <paramref name="procedure"/>'s body reads of each of its parameters, as the IR records it.</summary>
        public Dictionary<LocalName, Inferred> Infer(Procedure procedure) => Inferences(Of(procedure) ?? []);

        /// <summary>
        /// What <paramref name="procedure"/>'s body reads of its input parameter <paramref name="name"/> of a string type or <c>json</c>,
        /// declared or not: the tree of what its reads keep and fail on, or null where it has none, or a use stops it. Nothing is
        /// inferred from it, so a declaration still wins.
        /// </summary>
        public Node? Tree(Procedure procedure, string name)
        {
            var local = new LocalName(name);
            if (procedure is not { Body: SqlBody body }
                || procedure.Parameters.FirstOrDefault(p => new LocalName(p.Name) == local) is not { IsOutput: false } parameter
                || SchemaRules.ResolveType(model, parameter.Type)?.Type?.Family is not (TypeFamily.String or TypeFamily.Json))
            {
                return null;
            }

            var outcomes = ReadBody(this, procedure, procedure.Parameters, [local], Form.Statements, body.Statements.Statements);
            return outcomes.GetValueOrDefault(local) is { Stop: null, Root: { } root } ? root : null;
        }

        /// <summary>The type of <paramref name="procedure"/>'s parameter <paramref name="name"/>, with an alias type resolved; null where unknown.</summary>
        public ScalarType? ParameterType(Procedure procedure, string name)
        {
            var local = new LocalName(name);
            return procedure.Parameters.FirstOrDefault(p => new LocalName(p.Name) == local) is { } parameter
                && SchemaRules.ResolveType(model, parameter.Type)?.BuiltIn is { } builtIn
                ? ScalarType.Of(builtIn)
                : null;
        }

        /// <summary>
        /// Whether <paramref name="parameter"/> of a routine is one whose JSON may be inferred: an input parameter of a string type or
        /// <c>json</c>, not declared.
        /// </summary>
        private bool Candidate(Parameter parameter) =>
            !parameter.IsOutput && !declared(parameter)
            && SchemaRules.ResolveType(model, parameter.Type)?.Type?.Family is TypeFamily.String or TypeFamily.Json;

        /// <summary>The routine's outcomes, read once; null while it is being read, so that a call of it from below is a cycle.</summary>
        private Dictionary<LocalName, Outcome>? Of(Module routine)
        {
            if (read.TryGetValue(routine.Name, out var done))
                return done;
            if (!reading.Add(routine.Name))
                return null;
            try
            {
                return read[routine.Name] = Body(routine);
            }
            finally
            {
                reading.Remove(routine.Name);
            }
        }

        private Dictionary<LocalName, Outcome> Body(Module routine)
        {
            var parameters = routine switch
            {
                Procedure p => p.Parameters,
                Function f => f.Parameters,
                _ => [],
            };
            var names = parameters.Where(Candidate).Select(p => new LocalName(p.Name)).ToHashSet();
            if (names.Count == 0)
                return [];
            return routine switch
            {
                Procedure { Body: SqlBody body } => ReadBody(this, routine, parameters, names, Form.Statements, body.Statements.Statements),
                TableFunction { Body: SqlBody body } => ReadBody(this, routine, parameters, names, Form.Statements, body.Statements.Statements),
                ScalarFunction { Body: SqlBody body } => ReadBody(this, routine, parameters, names, Form.Scalar, body.Statements.Statements),
                InlineFunction inline => ReadBody(this, routine, parameters, names, Form.Inline, [inline.Query]),
                _ => [],
            };
        }

        /// <summary>
        /// What a caller passing <paramref name="argument"/> whole to <paramref name="target"/> of <paramref name="callee"/> takes:
        /// the callee's outcome for it, or why it can't be taken; null where the callee doesn't use it, so its value is lost.
        /// </summary>
        public Outcome? Passed(Module caller, Parameter argument, Module callee, Parameter target)
        {
            var name = $"{callee.Name}'s {target.Name}";
            Outcome Stopped(string why, bool readAsJson = false) => new()
            {
                Stop = new IrContentNotInferred(IrNotInferredBecause.Callee, $"{argument.Name} is passed whole to {name}, {why}", ""),
                ReadAsJson = readAsJson,
            };

            if (Unread(callee) is { } unread)
                return Stopped(unread);
            if (target.IsOutput)
                return Stopped("an OUTPUT parameter, whose JSON isn't inferred.");
            if (declared(target))
                return Stopped($"whose JSON is declared, not inferred: declare {argument.Name}'s too, under \"parameters\" in the config file.");
            if (Converted(argument, target) is { } changed)
                return Stopped(changed, Of(callee)?.GetValueOrDefault(new LocalName(target.Name))?.ReadAsJson ?? false);

            // A call of the same routine with the same parameter in the same place reads nothing the caller doesn't already: its tree is
            // the caller's own, and merging a tree with itself changes nothing. Any other cycle can't be read before itself.
            if (callee.Name == caller.Name && new LocalName(target.Name) == new LocalName(argument.Name))
                return new Outcome { Root = new Node(), ReadAsJson = false };
            if (Of(callee) is not { } outcomes)
                return Stopped($"which calls back to {caller.Name}, directly or through others: a cycle is not followed.");
            if (outcomes.GetValueOrDefault(new LocalName(target.Name)) is not { } outcome)
                return null;
            return outcome.Stop is { } stop
                ? Stopped($"whose JSON isn't inferred: {stop.Detail}", outcome.ReadAsJson)
                : outcome;
        }

        /// <summary>Why a callee's body can't be read: an encrypted or CLR one, or one whose definition that runs is in doubt.</summary>
        private static string? Unread(Module callee) => callee switch
        {
            Procedure { Body: ClrBody or NoBody } or ScalarFunction { Body: ClrBody or NoBody } or TableFunction { Body: ClrBody or NoBody } =>
                "a CLR routine, whose body is .NET code that isn't in the project.",
            Procedure { Body: EncryptedBody } or ScalarFunction { Body: EncryptedBody } or TableFunction { Body: EncryptedBody } =>
                "which is encrypted, so its body isn't in the source.",
            Procedure { Redefinition: not null } or Function { Redefinition: not null } =>
                "which is changed after its definition, so which body runs depends on the order the scripts run.",
            _ => null,
        };

        /// <summary>
        /// Why the text the callee sees isn't the caller's, so that its reads aren't reads of the caller's value: <c>json</c> to a
        /// string fails every call (257), and <c>nvarchar</c> or <c>nchar</c> to <c>varchar</c> or <c>char</c> replaces each character
        /// outside the code page, in a key as in a value (observed in <c>A_callee_s_parameter_type_decides_what_text_it_sees</c>).
        /// </summary>
        /// <remarks>
        /// A shorter callee is taken: it cuts the text without an error, and an object's or array's text cut short is never JSON, since
        /// its last character closes it (<c>JSON.stringify</c> writes no whitespace after it), so a read of it fails (13609) where it
        /// runs and no key is read under another name. The schema then accepts a value the call fails on, which only moves the failure
        /// to the server. A string to <c>json</c> is parsed, which fails on a scalar or text that isn't JSON, as every read does, and
        /// keeps the first of two keys, as a read of text does.
        /// </remarks>
        private string? Converted(Parameter from, Parameter to)
        {
            var source = SchemaRules.ResolveType(model, from.Type)?.Type;
            var target = SchemaRules.ResolveType(model, to.Type)?.Type;
            if (target?.Family is not (TypeFamily.String or TypeFamily.Json))
                return $"which is of {to.Type}, not a string or json, so the text is converted.";
            if (source?.Family == TypeFamily.Json && target.Family == TypeFamily.String)
                return $"a string, which a json value is never converted to implicitly: every call fails (257).";
            if (source is not null && source.IsAnyOf(BuiltInType.NVarChar, BuiltInType.NChar) && target.IsAnyOf(BuiltInType.VarChar, BuiltInType.Char))
                return $"which is of {to.Type}: the text is converted to its code page, which replaces each character outside it, in a key as in a value.";
            return null;
        }
    }

    /// <summary>
    /// A callee's reads of the parameter: what they keep, and, where the call is certain to run, what its reads certain to run fail
    /// on. A call that may not run fails on nothing, so it makes nothing required.
    /// </summary>
    private sealed class CalleeRead(Node tree, bool certain, Cause call) : IReading
    {
        public void Apply(Node root) => root.Absorb(tree, certain, call);
    }

    private sealed partial class Uses
    {
        /// <summary>
        /// An <c>EXEC</c> or <c>INSERT … EXEC</c>: each candidate passed whole to a procedure of the project, as one statement certain
        /// to run if the statement is.
        /// </summary>
        public override void Visit(ExecuteSpecification node)
        {
            if (node.ExecutableEntity is not ExecutableProcedureReference call)
                return;
            var passed = call.Parameters.Where(a => Candidate(a.ParameterValue) is not null).ToList();
            if (passed.Count == 0)
                return;

            var bound = binder.BindCall(node);
            var whole = certain && Current() is ExecuteStatement or InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource };
            foreach (var argument in passed)
            {
                var name = Candidate(argument.ParameterValue).GetValueOrDefault();
                taken.Add((VariableReference)argument.ParameterValue);
                if (argument.IsOutput)
                {
                    Stop(name, IrNotInferredBecause.Callee, $"{name} is passed as OUTPUT here, so the procedure called may replace it: {FragmentText.OneLine(Current())}", argument.ParameterValue);
                    continue;
                }

                if (bound is not ProcedureCall { Procedure: var callee })
                {
                    var why = bound switch
                    {
                        UnknowableCall unknowable => unknowable.Detail,
                        SystemProcedureCall system => $"{FragmentText.OneLine(node)} runs {system.Procedure.Name}, a system procedure.",
                        _ => $"{FragmentText.OneLine(node)} isn't a call of a procedure of the project.",
                    };
                    Stop(name, IrNotInferredBecause.Callee, $"{name} is passed whole here to a procedure whose JSON can't be taken: {why}", argument.ParameterValue);
                    continue;
                }

                var target = ProcedureArguments.Matched(call, callee).Where(m => ReferenceEquals(m.Value, argument.ParameterValue)).Select(m => m.Parameter).FirstOrDefault();
                if (target is null)
                {
                    Stop(name, IrNotInferredBecause.Callee, $"{name} is passed here as an argument {callee.Name} has no parameter for: {FragmentText.OneLine(node)}", argument.ParameterValue);
                    continue;
                }

                Pass(name, callee, target, whole, argument.ParameterValue);
            }
        }

        /// <summary>
        /// A table function in <c>FROM</c>: each candidate passed whole to one of the project, certain to run as the only source of a
        /// query certain to run, with no CTE, <c>WHERE</c>, <c>HAVING</c>, <c>TOP</c> or <c>OFFSET</c> (the rule <c>OPENJSON</c> follows).
        /// </summary>
        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            var passed = node.Parameters.Select((value, i) => (value, i)).Where(a => Candidate(a.value) is not null).ToList();
            if (passed.Count == 0)
                return;
            var callee = binder.BindFunction(node.SchemaObject);
            foreach (var (value, i) in passed)
            {
                var name = Candidate(value).GetValueOrDefault();
                taken.Add((VariableReference)value);
                if (callee is not KnownCallee { Function: var function } || i >= function.Parameters.Count)
                {
                    Stop(name, IrNotInferredBecause.Callee, $"{name} is passed whole here to {FragmentText.OneLine(node.SchemaObject)}, which isn't a function of the project, or has no parameter for it.", value);
                    continue;
                }

                Pass(name, function, function.Parameters[i], certain && OnlySource(Current(), node, form), value);
            }
        }

        /// <summary>
        /// A scalar function's call: each candidate passed whole to one of the project, certain to run only as the whole value of a
        /// <c>SET</c>, a <c>DECLARE</c>, a select list with no <c>FROM</c>, or (in a scalar function) its <c>RETURN</c>; anywhere else
        /// the call may be skipped where its value isn't needed (observed).
        /// </summary>
        private void Called(FunctionCall node, ObjectName name)
        {
            var passed = node.Parameters.Select((value, i) => (value, i)).Where(a => Candidate(a.value) is not null).ToList();
            if (passed.Count == 0)
                return;
            var function = model.FindFunction(name);
            foreach (var (value, i) in passed)
            {
                var candidate = Candidate(value).GetValueOrDefault();
                taken.Add((VariableReference)value);
                if (function is not ScalarFunction scalar || i >= scalar.Parameters.Count)
                {
                    Stop(candidate, IrNotInferredBecause.Callee, $"{candidate} is passed whole here to {name}, which isn't a scalar function of the project, or has no parameter for it.", value);
                    continue;
                }

                Pass(candidate, scalar, scalar.Parameters[i], certain && WholeValue(Current(), node, form), value);
            }
        }

        /// <summary>What passing <paramref name="name"/> whole to <paramref name="target"/> of <paramref name="callee"/> adds.</summary>
        private void Pass(LocalName name, Module callee, Parameter target, bool whole, TSqlFragment at)
        {
            var argument = parameters.First(p => new LocalName(p.Name) == name);
            switch (contents.Passed(routine, argument, callee, target))
            {
                case null:
                    // The callee doesn't use it: its value is lost there, which a read that keeps nothing says.
                    break;
                case { Stop: { } stop } outcome:
                    if (outcome.ReadAsJson)
                        ReadAsJson.Add(name);
                    Stop(name, stop.Because, stop.Detail, at);
                    break;
                case { Root: { } tree }:
                    Add(name, new CalleeRead(tree, whole, new Cause(At(at), $"{FragmentText.OneLine(Current()).TrimEnd(';')}, which passes it to {callee.Name}")));
                    break;
            }
        }
    }
}
