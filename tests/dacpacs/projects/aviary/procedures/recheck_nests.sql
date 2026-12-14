CREATE PROCEDURE aviary.recheck_nests
AS
CREATE TABLE #seen (id int NOT NULL);
INSERT INTO #seen (id) SELECT n.id FROM aviary.nest AS n;
ALTER TABLE aviary.nest CHECK CONSTRAINT ck_nest_grade;
SELECT s.id FROM #seen AS s;
