namespace Haruspex.Emit.Valibot;

/// <summary>How result objects treat keys their type does not list.</summary>
public enum ValibotObjects
{
    /// <summary><c>v.object</c>: unknown keys are removed when parsing. The default.</summary>
    Strip,

    /// <summary><c>v.strictObject</c>: an unknown key fails parsing.</summary>
    Strict,
}
