-- Compound strings: a channel's first letter for each sale, cut to the variable's twelve characters; the notes of the sales
-- up to a point joined, NULL when any is; the notes that exist, and the region codes by ||=, each joined from a value that is
-- NULL when the point is sale 12 or before, and stays NULL whatever is added; a code padded to its char length, so the letters
-- added after it are cut off; and nvarchar text added to a varchar variable, converted to its code page.
CREATE PROCEDURE flow.sale_letters
    @upto int
AS
SET NOCOUNT ON;

DECLARE @letters varchar(12) = '', @notes nvarchar(max) = N'', @since nvarchar(200) = IIF(@upto > 12, N'', NULL);
SELECT @letters += LEFT(s.channel, 1) FROM flow.sale AS s;
SELECT @notes += s.note FROM flow.sale AS s WHERE s.sale_id <= @upto;
SELECT @since += s.note FROM flow.sale AS s WHERE s.sale_id <= @upto AND s.note IS NOT NULL;

DECLARE @codes varchar(20) = IIF(@upto > 12, '', NULL);
SELECT @codes ||= r.code FROM flow.region AS r;

DECLARE @code char(5) = 'R', @plain varchar(10) = 'r';
SET @code += 'NTH';
SET @plain += N'é';

SELECT @letters AS letters, @notes AS notes, @since AS since, @code AS code, @plain AS plain, @codes AS codes;
