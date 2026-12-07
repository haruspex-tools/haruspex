-- varchar(10) under a UTF-8 collation counts bytes; the schema's maxLength counts characters, so it never refuses a label
-- the column keeps.
CREATE PROCEDURE crate.label_crate @label nvarchar(max)
AS
SELECT label, DATALENGTH(label) AS bytes
FROM OPENJSON(@label) WITH (label varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8 '$.label');
