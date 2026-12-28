-- Short text columns, each key read as another type too where the crate is numbered: a number or a boolean neither read keeps is
-- cut without an error where that branch doesn't run.
CREATE PROCEDURE crate.mark_crate @mark nvarchar(max), @numbered bit
AS
BEGIN
    SELECT code, tracking, sealed, [owner]
    FROM OPENJSON(@mark) WITH (
        code varchar(3) '$.code',
        tracking nvarchar(3) '$.tracking',
        sealed varchar(3) '$.sealed',
        [owner] varchar(3) '$.owner'
    );

    IF @numbered = 1
        SELECT number, tracking_id, is_sealed, JSON_VALUE(@mark, '$.owner') AS owner_name
        FROM OPENJSON(@mark) WITH (
            number int '$.code',
            tracking_id uniqueidentifier '$.tracking',
            is_sealed bit '$.sealed'
        );
END
