# A warning's number is the error of what it names

**Date:** 1 Jan 2027

**Decision.** The number in a warning is the error SQL Server gives for what the warning names. No warning says that it is the error SQL Server gives first. The pages of HAR2109 and HAR2110 say so, once, and the messages no longer say
"unless it finds another error first". This replaces what decisions 0230, 0232, 0234, 0257, 0266, 0272, 0288, 0292, 0296 and 0304 said of that phrase.

Of several errors it finds, haruspex still names the first in the order SQL Server gives them, and the tests still hold it to that order.

**Context.** A module may have several faults. SQL Server gives the error of one, or of a few, and haruspex doesn't look for every error there is. So whenever it found one fault, another might come first. The phrase stood in the
messages where haruspex had seen a reason to think so, and a message without it read as a promise. Each new construct needed its own check of what might come before it, and every one that was missed made the promise untrue.

Nobody gains by the promise. The object is refused and the fix is the same, whichever error is first. "`ABS(@x)`, which SQL Server refuses (error 8117)" is true whatever else the module holds.

**What the number claims.** With the fault it names as the only one, the server gives that number. Where the server gives another for that fault alone, the warning is wrong and has to be mended, whatever else the module holds.
This was observed for each place that had added the phrase, on SQL Server 2022 and 2025: a module with the fault, and the same one with only the warning's own remedy applied. Where the server's own error stayed, it was another fault's.

**The one exception** is a set operation. Its values may be refused for another error than the one haruspex works out, as the error depends on the type each column takes, and that type may not be known
([decision 0288](0288-a-set-operation-is-refused-by-the-type-each-column-takes.md)). `SELECT CHOOSE(1, q.i) … EXCEPT SELECT q.tx …` has one fault, and haruspex says 5335 where the server gives 206. So that message says
"error 5335, or another for the same values". The doubt is about the fault named, and no later error takes it up.

**How the tests hold it.** A server test compares the number with the first one the server gives. Where haruspex names another, the test lists the pair, and the server must give haruspex's number once the other fault is taken out.
Any other difference fails.

**Alternatives.**

- *Saying on every message that another error may come first* tells nobody anything about theirs.
- *Listing everything that could come first,* so that a plain number is surely the first. It needs a rule for every kind of syntax, option, hint and call, and one more for each new construct. In the modules measured it would have left about one number in four in
  doubt all the same.
- *Naming no number* leaves the reader without the one thing to search for.
