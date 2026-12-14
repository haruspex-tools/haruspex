CREATE TRIGGER watch_logins ON ALL SERVER FOR DROP_LOGIN
AS
PRINT N'A login was dropped.';
