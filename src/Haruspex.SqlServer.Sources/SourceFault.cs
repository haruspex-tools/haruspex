namespace Haruspex.SqlServer.Sources;

/// <summary>Why a file of SQL has no text, and where the text stops.</summary>
/// <param name="Why">Why, as a clause that starts "it" or "the" and has no full stop, the same on every platform.</param>
/// <param name="Line">The line of the first thing that can't be read, counted as the parser counts lines; 1 when the file can't be opened.</param>
/// <param name="Column">Its column, in UTF-16 units from 1, as the parser counts them; 1 when the file can't be opened.</param>
/// <param name="Opened">Whether the file was opened, and what it holds is the fault.</param>
public sealed record SourceFault(string Why, int Line, int Column, bool Opened)
{
    /// <summary>The clause with what to do about it: a file that was opened is mended by saving it again.</summary>
    public string WithAdvice => Opened ? $"{Why}. Save it again as UTF-8." : $"{Why}.";
}
