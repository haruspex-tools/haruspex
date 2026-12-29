using System.Reflection;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Which properties of the format the baseline's fit (<see cref="IrFit"/>) and the comparison (<see cref="IrComparison"/>) read. Each is
/// observed: a copy of a document that differs in one property alone is given to both, and a property no copy of which changes what they
/// find is one they don't read. Every such property is listed here with the reason, so one added to the format fails this test until it is read or
/// explained. The fit's two directions are apart, since a claim read for a parameter and not for a result is half read.
/// </summary>
public class IrReadersTests
{
    private const string Provenance = "it says where a claim comes from or why it holds, or describes it, and is no claim";

    private const string Source = "it says what the document was read from and how, and what that changes is in the types";

    private const string InTheTypes = "it is what a declaration or a setting says, and what that changes is in the types";

    private const string NameOfAType = "it is a name in the code written, or follows from the types, which are compared by what they hold";

    private const string ByPlace = "a result set is read by its place (docs/decisions/0068-a-baseline-fits-when-the-running-application-accepts-every-value.md)";

    private const string ByItsKey = "it is the name the definition is found under, and the definition is what is compared";

    private const string ByDefinition = "the definition it names is compared where both documents hold it, and the SQL type says the name";

    private const string Text = "the application sends the text it was built with, which check says apart (HAR6031)";

    private const string ReturnCode = "the application was built to read no code, and check says a function's changed shape apart (HAR6028)";

    private const string Step = "the application's schema takes any number there (docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md)";

    private const string Declared = "the parameter's declaration is compared, which says the schema its JSON is declared by";

    private const string AnyFold = "a value matched by a fold can't be shown either way in a parameter's JSON, whichever fold it is";

    private const string Unknown = "the application's schema takes any value where a result's type is unknown";

    private const string WhyUnknown = "why something isn't known is a reason, and that it isn't known is the claim";

    private const string OnlyParameters = "only a parameter has one, or only a parameter's JSON says it";

    private const string OnlyResults = "only a result has one";

    /// <summary>
    /// The properties not read, each with why the fit doesn't for a result, the fit doesn't for a parameter, and the comparison doesn't; null where it does.
    /// A null's reason is read in one place alone, a tuple in a parameter's JSON, which is undecided where the two differ at all.
    /// </summary>
    private static readonly (Type Record, string Property, string? Results, string? Parameters, string? Comparison)[] NotRead =
    [
        (typeof(IrArray), nameof(IrArray.ItemsMayBeNonNull), OnlyParameters, null, null),
        (typeof(IrAssembly), nameof(IrAssembly.Version), OnlyParameters, null, null),
        (typeof(IrAssembly), nameof(IrAssembly.Sha256), OnlyParameters, null, null),
        (typeof(IrAssembly), nameof(IrAssembly.PermissionSet), OnlyParameters, null, null),
        (typeof(IrAssembly), nameof(IrAssembly.References), OnlyParameters, null, null),
        (typeof(IrAssembly), nameof(IrAssembly.At), Provenance, Provenance, Provenance),
        (typeof(IrBaselineOnly), nameof(IrBaselineOnly.Baseline), Provenance, Provenance, Provenance),
        (typeof(IrBothSides), nameof(IrBothSides.Baseline), Provenance, Provenance, Provenance),
        (typeof(IrBothSides), nameof(IrBothSides.Candidate), Provenance, Provenance, Provenance),
        (typeof(IrBound), nameof(IrBound.From), Provenance, Provenance, Provenance),
        (typeof(IrBuild), nameof(IrBuild.Version), Source, Source, Provenance),
        (typeof(IrBuild), nameof(IrBuild.Commit), Source, Source, Provenance),
        (typeof(IrCandidateOnly), nameof(IrCandidateOnly.Candidate), Provenance, Provenance, Provenance),
        (typeof(IrCanonicalMatch), nameof(IrCanonicalMatch.FoldName), null, AnyFold, null),
        (typeof(IrCanonicalMatch), nameof(IrCanonicalMatch.Fold), null, AnyFold, null),
        (typeof(IrClrType), nameof(IrClrType.Schema), OnlyParameters, null, null),
        (typeof(IrClrType), nameof(IrClrType.Name), OnlyParameters, null, null),
        (typeof(IrClrType), nameof(IrClrType.Assembly), OnlyParameters, null, null),
        (typeof(IrClrType), nameof(IrClrType.Class), OnlyParameters, null, null),
        (typeof(IrClrType), nameof(IrClrType.At), Provenance, Provenance, Provenance),
        (typeof(IrColumnDeclaration), nameof(IrColumnDeclaration.Column), InTheTypes, InTheTypes, null),
        (typeof(IrColumnDeclaration), nameof(IrColumnDeclaration.Schema), InTheTypes, InTheTypes, null),
        (typeof(IrColumnDeclaration), nameof(IrColumnDeclaration.Pointer), InTheTypes, InTheTypes, null),
        (typeof(IrColumnDeclaration), nameof(IrColumnDeclaration.Files), InTheTypes, InTheTypes, null),
        (typeof(IrContentNotInferred), nameof(IrContentNotInferred.Because), OnlyParameters, null, WhyUnknown),
        (typeof(IrContentNotInferred), nameof(IrContentNotInferred.Detail), Provenance, Provenance, Provenance),
        (typeof(IrContentNotInferred), nameof(IrContentNotInferred.At), Provenance, Provenance, Provenance),
        (typeof(IrDeclarations), nameof(IrDeclarations.Columns), InTheTypes, InTheTypes, null),
        (typeof(IrDeclarations), nameof(IrDeclarations.Endpoints), InTheTypes, InTheTypes, null),
        (typeof(IrDeclarations), nameof(IrDeclarations.Parameters), InTheTypes, InTheTypes, null),
        (typeof(IrDeclarations), nameof(IrDeclarations.Functions), InTheTypes, InTheTypes, null),
        (typeof(IrDigits), nameof(IrDigits.From), Provenance, Provenance, Provenance),
        (typeof(IrDocument), nameof(IrDocument.Source), Source, null, null),
        (typeof(IrDocument), nameof(IrDocument.Unknowns), Unknown, null, WhyUnknown),
        (typeof(IrDocument), nameof(IrDocument.TableTypes), OnlyParameters, null, null),
        (typeof(IrDocument), nameof(IrDocument.XmlSchemaCollections), OnlyParameters, null, null),
        (typeof(IrDocument), nameof(IrDocument.ClrTypes), OnlyParameters, null, null),
        (typeof(IrDocument), nameof(IrDocument.Assemblies), OnlyParameters, null, null),
        (typeof(IrDocument), nameof(IrDocument.Declarations), InTheTypes, InTheTypes, null),
        (typeof(IrDocument), nameof(IrDocument.Overrides), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Method), InTheTypes, InTheTypes, null),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Address), InTheTypes, InTheTypes, null),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Schema), InTheTypes, InTheTypes, null),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Pointer), InTheTypes, InTheTypes, null),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Files), InTheTypes, InTheTypes, null),
        (typeof(IrEndpointDeclaration), nameof(IrEndpointDeclaration.Document), InTheTypes, InTheTypes, null),
        (typeof(IrFacets), nameof(IrFacets.Step), Step, null, null),
        (typeof(IrFactSource), nameof(IrFactSource.Kind), Provenance, Provenance, Provenance),
        (typeof(IrFactSource), nameof(IrFactSource.Ref), Provenance, Provenance, Provenance),
        (typeof(IrField), nameof(IrField.MayBeRequired), OnlyParameters, null, null),
        (typeof(IrField), nameof(IrField.Reads), OnlyParameters, null, null),
        (typeof(IrField), nameof(IrField.From), Provenance, Provenance, Provenance),
        (typeof(IrField), nameof(IrField.Sides), Provenance, Provenance, Provenance),
        (typeof(IrField), nameof(IrField.Description), Provenance, Provenance, Provenance),
        (typeof(IrFieldSide), nameof(IrFieldSide.Presence), Provenance, Provenance, Provenance),
        (typeof(IrFieldSide), nameof(IrFieldSide.NullableBecause), Provenance, Provenance, Provenance),
        (typeof(IrFieldSide), nameof(IrFieldSide.Sql), Provenance, Provenance, Provenance),
        (typeof(IrFieldSide), nameof(IrFieldSide.From), Provenance, Provenance, Provenance),
        (typeof(IrFold), nameof(IrFold.Ignored), null, AnyFold, null),
        (typeof(IrFold), nameof(IrFold.Classes), null, AnyFold, null),
        (typeof(IrFunctionDeclaration), nameof(IrFunctionDeclaration.Function), InTheTypes, InTheTypes, null),
        (typeof(IrFunctionDeclaration), nameof(IrFunctionDeclaration.Column), InTheTypes, InTheTypes, null),
        (typeof(IrFunctionDeclaration), nameof(IrFunctionDeclaration.Schema), InTheTypes, InTheTypes, null),
        (typeof(IrFunctionDeclaration), nameof(IrFunctionDeclaration.Pointer), InTheTypes, InTheTypes, null),
        (typeof(IrFunctionDeclaration), nameof(IrFunctionDeclaration.Files), InTheTypes, InTheTypes, null),
        (typeof(IrKeyRead), nameof(IrKeyRead.By), OnlyParameters, null, null),
        (typeof(IrKeyRead), nameof(IrKeyRead.Type), OnlyParameters, null, null),
        (typeof(IrKeyRead), nameof(IrKeyRead.Collation), OnlyParameters, null, null),
        (typeof(IrKeyRead), nameof(IrKeyRead.Certain), OnlyParameters, null, null),
        (typeof(IrLength), nameof(IrLength.From), Provenance, Provenance, Provenance),
        (typeof(IrMinLength), nameof(IrMinLength.From), Provenance, Provenance, Provenance),
        (typeof(IrNullAccepted), nameof(IrNullAccepted.Because), Provenance, Provenance, Provenance),
        (typeof(IrNullReason), nameof(IrNullReason.Rule), Provenance, null, Provenance),
        (typeof(IrNullReason), nameof(IrNullReason.At), Provenance, null, Provenance),
        (typeof(IrNullReason), nameof(IrNullReason.Detail), Provenance, null, Provenance),
        (typeof(IrNullRefused), nameof(IrNullRefused.By), Provenance, Provenance, Provenance),
        (typeof(IrNullRefused), nameof(IrNullRefused.DefaultRefused), OnlyParameters, null, null),
        (typeof(IrObject), nameof(IrObject.Name), NameOfAType, NameOfAType, null),
        (typeof(IrObject), nameof(IrObject.At), Provenance, Provenance, Provenance),
        (typeof(IrObject), nameof(IrObject.Parameters), OnlyParameters, null, null),
        (typeof(IrObject), nameof(IrObject.Results), null, OnlyResults, null),
        (typeof(IrObject), nameof(IrObject.Text), Text, Text, null),
        (typeof(IrObject), nameof(IrObject.ReturnsCode), ReturnCode, ReturnCode, null),
        (typeof(IrObject), nameof(IrObject.Description), Provenance, Provenance, Provenance),
        (typeof(IrObjectType), nameof(IrObjectType.Identity), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrObjectType), nameof(IrObjectType.Recursive), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrObjectType), nameof(IrObjectType.NameDeclared), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrOverride), nameof(IrOverride.Object), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrOverride), nameof(IrOverride.Path), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrOverride), nameof(IrOverride.Setting), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrOverride), nameof(IrOverride.Why), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrOverride), nameof(IrOverride.Via), InTheTypes, InTheTypes, InTheTypes),
        (typeof(IrPackage), nameof(IrPackage.Name), Source, Source, Provenance),
        (typeof(IrPackage), nameof(IrPackage.Sha256), Source, Source, Provenance),
        (typeof(IrPackageReference), nameof(IrPackageReference.Name), Source, Source, Provenance),
        (typeof(IrPackageReference), nameof(IrPackageReference.Sha256), Source, Source, Provenance),
        (typeof(IrPackageReference), nameof(IrPackageReference.Database), Source, Source, Provenance),
        (typeof(IrParameter), nameof(IrParameter.Name), OnlyParameters, null, null),
        (typeof(IrParameter), nameof(IrParameter.Type), OnlyParameters, null, null),
        (typeof(IrParameter), nameof(IrParameter.HasDefault), OnlyParameters, null, null),
        (typeof(IrParameter), nameof(IrParameter.Passing), OnlyParameters, null, null),
        (typeof(IrParameter), nameof(IrParameter.XmlSchemaCollection), OnlyParameters, null, ByDefinition),
        (typeof(IrParameter), nameof(IrParameter.ClrType), OnlyParameters, null, ByDefinition),
        (typeof(IrParameter), nameof(IrParameter.Description), Provenance, Provenance, Provenance),
        (typeof(IrParameter), nameof(IrParameter.Content), OnlyParameters, null, Declared),
        (typeof(IrParameter), nameof(IrParameter.InferredContent), OnlyParameters, null, null),
        (typeof(IrParameter), nameof(IrParameter.ContentNotInferred), OnlyParameters, null, WhyUnknown),
        (typeof(IrParameterDeclaration), nameof(IrParameterDeclaration.Parameter), InTheTypes, InTheTypes, null),
        (typeof(IrParameterDeclaration), nameof(IrParameterDeclaration.Schema), InTheTypes, InTheTypes, null),
        (typeof(IrParameterDeclaration), nameof(IrParameterDeclaration.Pointer), InTheTypes, InTheTypes, null),
        (typeof(IrParameterDeclaration), nameof(IrParameterDeclaration.Files), InTheTypes, InTheTypes, null),
        (typeof(IrPassedIn), nameof(IrPassedIn.Null), OnlyParameters, null, null),
        (typeof(IrPassedTable), nameof(IrPassedTable.TableType), OnlyParameters, null, null),
        (typeof(IrRefusal), nameof(IrRefusal.At), Provenance, Provenance, Provenance),
        (typeof(IrRefusal), nameof(IrRefusal.Error), Provenance, Provenance, Provenance),
        (typeof(IrResult), nameof(IrResult.Encoding), null, OnlyResults, null),
        (typeof(IrResult), nameof(IrResult.Type), null, OnlyResults, null),
        (typeof(IrResult), nameof(IrResult.AbsentBecause), null, OnlyResults, null),
        (typeof(IrResult), nameof(IrResult.MissingBecause), null, OnlyResults, null),
        (typeof(IrResult), nameof(IrResult.Name), ByPlace, ByPlace, null),
        (typeof(IrResult), nameof(IrResult.Cardinality), null, OnlyResults, null),
        (typeof(IrServiceDocument), nameof(IrServiceDocument.Address), InTheTypes, InTheTypes, null),
        (typeof(IrServiceDocument), nameof(IrServiceDocument.OpenApi), InTheTypes, InTheTypes, null),
        (typeof(IrSessionOption), nameof(IrSessionOption.Name), Source, Source, null),
        (typeof(IrSessionOption), nameof(IrSessionOption.On), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.Dialect), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.Session), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.Package), Source, Source, Provenance),
        (typeof(IrSource), nameof(IrSource.WrittenBy), Source, Source, Provenance),
        (typeof(IrSource), nameof(IrSource.References), Source, Source, Provenance),
        (typeof(IrSource), nameof(IrSource.Builds), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.CompatibilityLevel), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.Collation), Source, null, null),
        (typeof(IrSource), nameof(IrSource.Assumptions), Source, null, null),
        (typeof(IrSource), nameof(IrSource.Path), Source, Source, Provenance),
        (typeof(IrSource), nameof(IrSource.Paths), Source, Source, null),
        (typeof(IrSource), nameof(IrSource.Files), Source, Source, Provenance),
        (typeof(IrSource), nameof(IrSource.Baseline), Source, Source, null),
        (typeof(IrSourceColumn), nameof(IrSourceColumn.Column), Provenance, Provenance, Provenance),
        (typeof(IrSourceColumn), nameof(IrSourceColumn.Sql), Provenance, Provenance, Provenance),
        (typeof(IrSourceColumn), nameof(IrSourceColumn.At), Provenance, Provenance, Provenance),
        (typeof(IrStep), nameof(IrStep.Value), Step, null, Declared),
        (typeof(IrStep), nameof(IrStep.From), Provenance, Provenance, Provenance),
        (typeof(IrTableColumn), nameof(IrTableColumn.Name), OnlyParameters, null, null),
        (typeof(IrTableColumn), nameof(IrTableColumn.Sql), OnlyParameters, null, null),
        (typeof(IrTableColumn), nameof(IrTableColumn.Nullable), OnlyParameters, null, null),
        (typeof(IrTableColumn), nameof(IrTableColumn.Type), OnlyParameters, null, null),
        (typeof(IrTableColumn), nameof(IrTableColumn.XmlSchemaCollection), OnlyParameters, null, ByDefinition),
        (typeof(IrTableColumn), nameof(IrTableColumn.ClrType), OnlyParameters, null, ByDefinition),
        (typeof(IrTableColumn), nameof(IrTableColumn.Generated), OnlyParameters, null, null),
        (typeof(IrTableColumn), nameof(IrTableColumn.Collation), OnlyParameters, null, null),
        (typeof(IrTableKey), nameof(IrTableKey.Columns), OnlyParameters, null, null),
        (typeof(IrTableKey), nameof(IrTableKey.IgnoresDuplicates), OnlyParameters, null, null),
        (typeof(IrTableType), nameof(IrTableType.Schema), OnlyParameters, null, null),
        (typeof(IrTableType), nameof(IrTableType.Name), OnlyParameters, null, null),
        (typeof(IrTableType), nameof(IrTableType.Columns), OnlyParameters, null, null),
        (typeof(IrTableType), nameof(IrTableType.At), Provenance, Provenance, Provenance),
        (typeof(IrTableType), nameof(IrTableType.Keys), OnlyParameters, null, null),
        (typeof(IrTableType), nameof(IrTableType.Checks), OnlyParameters, null, null),
        (typeof(IrTypeIdentity), nameof(IrTypeIdentity.Owner), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrTypeIdentity), nameof(IrTypeIdentity.Object), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrTypeIdentity), nameof(IrTypeIdentity.Path), NameOfAType, NameOfAType, NameOfAType),
        (typeof(IrUnknown), nameof(IrUnknown.Object), Unknown, null, WhyUnknown),
        (typeof(IrUnknown), nameof(IrUnknown.Path), Unknown, null, WhyUnknown),
        (typeof(IrUnknown), nameof(IrUnknown.Reason), Unknown, null, WhyUnknown),
        (typeof(IrUnknown), nameof(IrUnknown.Detail), Unknown, null, WhyUnknown),
        (typeof(IrUnknown), nameof(IrUnknown.At), Provenance, Provenance, Provenance),
        (typeof(IrUnknownType), nameof(IrUnknownType.Reason), Unknown, null, WhyUnknown),
        (typeof(IrValueSet), nameof(IrValueSet.From), Provenance, Provenance, Provenance),
        (typeof(IrWhole), nameof(IrWhole.From), Provenance, Provenance, Provenance),
        (typeof(IrXmlSchema), nameof(IrXmlSchema.TargetNamespace), OnlyParameters, null, null),
        (typeof(IrXmlSchema), nameof(IrXmlSchema.Sha256), OnlyParameters, null, null),
        (typeof(IrXmlSchemaCollection), nameof(IrXmlSchemaCollection.Schema), ByItsKey, ByItsKey, ByItsKey),
        (typeof(IrXmlSchemaCollection), nameof(IrXmlSchemaCollection.Name), ByItsKey, ByItsKey, ByItsKey),
        (typeof(IrXmlSchemaCollection), nameof(IrXmlSchemaCollection.Schemas), ByItsKey, null, null),
        (typeof(IrXmlSchemaCollection), nameof(IrXmlSchemaCollection.At), Provenance, Provenance, Provenance),
    ];

    /// <summary>
    /// The sample that holds every property of the format, with each of its scalars also the type of a parameter, and each of its results' types also a parameter's
    /// declared JSON, so that both directions meet every type.
    /// </summary>
    private static IrDocument Sample { get; } = WithEveryTypeSent(IrSamples.Inferred);

    /// <summary>
    /// The sample with its inferred JSON required, never null and with a key more, and given where it isn't inferred, and with a type's definition gone: what
    /// some properties say of a value matters only against another document that says more or less of it.
    /// </summary>
    private static IrDocument Firmer { get; } = Sample with
    {
        Objects = [.. Sample.Objects.Select(o => o with
        {
            Parameters = [.. o.Parameters.Select(p => p.Name switch
            {
                "@items" => p with { InferredContent = new IrArray(new IrRef("GetOrderItemsJson")) },
                "@notes" => p with { ContentNotInferred = null, InferredContent = new IrRef("GetOrderItemsJson") },
                "@spot" => p with { ClrType = null },
                _ => p,
            })],
        })],
        Types = Sample.Types.ToDictionary(
            t => t.Key,
            t => t.Key != "GetOrderItemsJson" ? t.Value : t.Value with
            {
                Fields =
                [
                    .. t.Value.Fields.Select(f => f with { Presence = IrPresence.Always, NullableBecause = [], MayBeRequired = false }),
                    new IrField("gift", new IrScalar(IrScalarKind.Boolean, null, null), IrPresence.Optional, []),
                ],
            },
            StringComparer.Ordinal),
    };

    [Fact]
    public void Every_property_of_the_ir_is_read_by_the_fit_and_the_comparison_or_listed_with_the_reason_it_is_not()
    {
        // What is found of the whole document, a changed collation or assumption, is read beside the parameters.
        var results = Read(Fit(f => f.Change.Object.Length > 0 && !f.Change.Path.StartsWith("parameters", StringComparison.Ordinal)));
        var parameters = Read(Fit(f => !f.Change.Path.StartsWith("results", StringComparison.Ordinal)));
        var comparison = Read([(one, other) => [.. IrComparison.Compare(one, other).Select(c => c.ToString())]]);

        var listed = NotRead.ToDictionary(r => (r.Record, r.Property));
        Assert.Empty(listed.Keys.Except(IrMutations.Properties.Select(Key)));
        Assert.Empty(IrMutations.Properties.SelectMany(p =>
        {
            var row = listed.GetValueOrDefault(Key(p));
            return new[]
            {
                Wrong(p, "the fit of a result", results, row.Results),
                Wrong(p, "the fit of a parameter", parameters, row.Parameters),
                Wrong(p, "the comparison", comparison, row.Comparison),
            }.OfType<string>();
        }));
    }

    private static (Type Record, string Property) Key(PropertyInfo property) => (property.DeclaringType!, property.Name);

    /// <summary>What is wrong where a property read is listed, or one not read isn't.</summary>
    private static string? Wrong(PropertyInfo property, string reader, HashSet<PropertyInfo> read, string? why) => (read.Contains(property), why) switch
    {
        (true, { }) => $"{property.DeclaringType!.Name}.{property.Name} is listed as not read by {reader}, which reads it",
        (false, null) => $"{property.DeclaringType!.Name}.{property.Name} is not read by {reader}, and isn't listed with why",
        _ => null,
    };

    /// <summary>The fit's findings that <paramref name="counted"/> keeps, under the default settings and under the strict ones.</summary>
    private static Func<IrDocument, IrDocument, List<string>>[] Fit(Func<IrFitFinding, bool> counted) =>
    [
        .. new IrFitOptions[] { new() { Content = true, BaselineInferred = true }, new() { Content = true, StrictObjects = true } }
            .Select(options => (Func<IrDocument, IrDocument, List<string>>)((one, other) => [.. IrFit.Of(one, other, options).Where(counted).Select(f => $"{f}: {f.Why}")])),
    ];

    /// <summary>
    /// The properties a change of which, on either side, against the same document or the firmer one, changes what is found, each with
    /// those that hold it.
    /// </summary>
    private static HashSet<PropertyInfo> Read(Func<IrDocument, IrDocument, List<string>>[] readers)
    {
        var questions = readers.SelectMany(r => new[] { Sample, Firmer }.SelectMany(partner => new Func<IrDocument, List<string>>[] { d => r(d, partner), d => r(partner, d) }))
            .Select(ask => (Ask: ask, Unchanged: ask(Sample)))
            .ToList();
        var read = new HashSet<PropertyInfo>();
        foreach (var (path, copy) in IrMutations.Of(Sample))
        {
            if (!path.All(read.Contains) && questions.Exists(q => Differs(q.Ask, copy, q.Unchanged)))
                read.UnionWith(path);
        }

        return read;
    }

    /// <summary>
    /// Whether a changed document is answered otherwise. One that no longer holds together, such as one that names a type it doesn't
    /// have, can't be asked about, and says nothing.
    /// </summary>
    private static bool Differs(Func<IrDocument, List<string>> ask, IrDocument copy, List<string> unchanged)
    {
        try
        {
            return !ask(copy).SequenceEqual(unchanged);
        }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static IrDocument WithEveryTypeSent(IrDocument document)
    {
        // A minimum of three units, since one of a single unit is as many characters as units whichever it counts.
        var code = new IrScalar(IrScalarKind.String, null, "nvarchar(9)", new IrFacets(MinLength: new IrMinLength(3, new IrFactSource(IrFactSourceKind.Check, "sales.orders.code"))));

        // Not one with a fold, which a document holds once: a copy that changes it in one of two places holds two of one name.
        var scalars = document.Types.Values.SelectMany(t => t.Fields).Select(f => f.Type).OfType<IrScalar>()
            .Where(s => s.Facets?.Values?.Match is not IrCanonicalMatch)
            .Append(code)
            .Distinct();
        var results = document.Objects.SelectMany(o => o.Results ?? []).Select(r => r.Type).Distinct();
        return document with
        {
            Objects = [.. document.Objects.Select(o => o.Id != "sales.get_order" ? o : o with
            {
                Parameters =
                [
                    .. o.Parameters,
                    .. scalars.Select((type, i) => new IrParameter($"@scalar{i}", type, HasDefault: false, Passing: new IrPassedIn())),
                    .. results.Select((type, i) => new IrParameter($"@json{i}", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), HasDefault: false, Passing: new IrPassedIn()) { Content = type }),
                ],
            })],
            Types = document.Types.ToDictionary(
                t => t.Key,
                t => t.Key != "FindOrdersRow" ? t.Value : t.Value with { Fields = [.. t.Value.Fields, new IrField("code", code, IrPresence.Always, [])] },
                StringComparer.Ordinal),
        };
    }
}
