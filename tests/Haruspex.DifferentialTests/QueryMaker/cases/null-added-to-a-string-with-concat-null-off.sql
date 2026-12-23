-- Written by hand, from the review of the rule.
-- claim: returned type varchar: the IR's length or digits differ
-- status: fixed
-- reason: NULL added to a string is the string where a caller sets CONCAT_NULL_YIELDS_NULL off, so the COALESCE isn't folded to the literal
-- server: varchar(17), where the IR said varchar(6)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE TABLE qm.shelf
(
    id int NOT NULL
);
GO
CREATE TABLE qm.crate
(
    id int NOT NULL,
    shelf_id int NOT NULL
);
GO
INSERT INTO qm.shelf (id) VALUES (1);
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT COALESCE(CAST(NULL AS varchar(16)) + 'a', 'crates') AS c1 FROM qm.shelf AS s;
GO
SET CONCAT_NULL_YIELDS_NULL OFF;
EXEC qm.p0001;
