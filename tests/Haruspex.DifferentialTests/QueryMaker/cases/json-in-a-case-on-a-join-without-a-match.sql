-- Written by hand, from the review of the rule.
-- claim: claim results[0][].c*<json>.j: a string holding JSON
-- status: fixed
-- reason: the plan folds IS NULL of a column whose outer join gives no row, and a constructor then writes the result it takes as JSON
-- server: {"j":{"id":1}}, where the IR said j is a string or null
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
SELECT JSON_OBJECT('j': CASE WHEN c.id IS NULL THEN JSON_OBJECT('id': s.id) END) AS c1
FROM qm.shelf AS s LEFT JOIN qm.crate AS c ON c.shelf_id = s.id WHERE c.id IS NULL;
GO
EXEC qm.p0001;
