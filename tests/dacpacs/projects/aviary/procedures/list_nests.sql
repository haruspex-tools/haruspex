CREATE PROCEDURE aviary.list_nests
AS
SELECT n.id, n.grade FROM aviary.nest AS n;
