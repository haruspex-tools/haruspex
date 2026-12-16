using System.Text;

namespace Haruspex.Emit.Mssql.Planning;

/// <summary>
/// The name a function executes its procedure by: every part of the IR's id in brackets, each <c>]</c> doubled
/// (docs/decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md).
/// </summary>
/// <remarks>
/// The id is split by the IR's own rule (src/Haruspex.Ir/README.md, "The brackets are the IR's"): parts joined by dots, a part
/// that holds a dot or a bracket written in brackets with each <c>]</c> doubled, and in an object's id a part that is empty or ends
/// with a space bracketed too. That rule brackets less than T-SQL needs: a space inside a part, a quote, a hyphen or a semicolon
/// leaves it bare in the id, and the pinned mssql driver refuses such a name with
/// <c>EINJECT</c> before anything is sent, while a bracketed one reaches its own procedure (observed:
/// <c>A_procedure_whose_names_hold_awkward_characters_is_called_through_its_function</c>).
/// </remarks>
internal static class ProcedureNames
{
    /// <summary>The most parts a T-SQL name has: server, database, schema and object.</summary>
    private const int MostParts = 4;

    /// <summary>The id's parts, each bracketed, joined by dots; null when the id doesn't split by the IR's rule into one to four parts.</summary>
    public static string? Bracketed(string id)
    {
        var parts = new List<string>();
        var at = 0;
        while (true)
        {
            var part = new StringBuilder();
            if (at < id.Length && id[at] == '[')
            {
                at++;
                while (true)
                {
                    if (at == id.Length)
                        return null;
                    if (id[at] == ']')
                    {
                        if (at + 1 < id.Length && id[at + 1] == ']')
                        {
                            part.Append(']');
                            at += 2;
                            continue;
                        }

                        at++;
                        break;
                    }

                    part.Append(id[at++]);
                }
            }
            else
            {
                var end = id.IndexOf('.', at);
                var bare = end < 0 ? id[at..] : id[at..end];

                // A bare part is never empty and never holds a bracket: the IR writes such a part in brackets.
                if (bare.Length == 0 || bare.AsSpan().IndexOfAny('[', ']') >= 0)
                    return null;
                part.Append(bare);
                at += bare.Length;
            }

            parts.Add("[" + part.ToString().Replace("]", "]]", StringComparison.Ordinal) + "]");
            if (at == id.Length)
                break;
            if (id[at] != '.')
                return null;
            at++;
        }

        return parts.Count <= MostParts ? string.Join(".", parts) : null;
    }
}
