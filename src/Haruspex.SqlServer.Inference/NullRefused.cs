using Haruspex.Collections;

namespace Haruspex.SqlServer.Inference;

/// <summary>A NULL argument fails every call: no path it takes succeeds, and at least one error ends one.</summary>
internal sealed record NullRefused : NullArgument
{
    /// <param name="by">Each statement that ends a path the NULL takes, in the order of the body: at least one.</param>
    public NullRefused(EquatableArray<NullError> by)
    {
        By = by;
    }

    /// <summary>Each statement that ends a path the NULL takes, in the order of the body: at least one, and an empty list throws.</summary>
    public EquatableArray<NullError> By
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count > 0 ? value : throw new ArgumentException("NullRefused.By can't be empty: a refused parameter names what refuses it.", nameof(value));
        }
    }
}
