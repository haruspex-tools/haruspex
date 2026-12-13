-- Every date and time type as an OUTPUT parameter, each moved on and beside the column that holds the same.
CREATE PROCEDURE till.next_shift
    @opened_at datetime2(0) OUTPUT,
    @day date = NULL OUTPUT,
    @logged_at datetime = NULL OUTPUT,
    @rota_slot smalldatetime = NULL OUTPUT,
    @till_time time(3) = NULL OUTPUT,
    @stamped_at datetimeoffset(7) = NULL OUTPUT,
    @clocked_at datetime2(7) = NULL OUTPUT
AS
SET @opened_at = DATEADD(day, 1, @opened_at);
SET @day = DATEADD(day, 1, @day);
SET @logged_at = DATEADD(day, 1, @logged_at);
SET @rota_slot = DATEADD(day, 1, @rota_slot);
SET @till_time = DATEADD(hour, 1, @till_time);
SET @stamped_at = DATEADD(day, 1, @stamped_at);
SET @clocked_at = DATEADD(day, 1, @clocked_at);
SELECT @opened_at AS opened_at, @day AS day, @logged_at AS logged_at, @rota_slot AS rota_slot, @till_time AS till_time,
    @stamped_at AS stamped_at, @clocked_at AS clocked_at;
