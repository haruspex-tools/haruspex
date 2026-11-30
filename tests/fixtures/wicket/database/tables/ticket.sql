CREATE TABLE wicket.ticket (
    ticket_id int NOT NULL PRIMARY KEY,
    code nvarchar(20) NOT NULL,
    zone tinyint NOT NULL,
    holder nvarchar(40) NULL
);
