-- A columnstore index, which SQL Server may scan for the ticket.
CREATE TABLE silo.delivery
(
    delivery_id int         NOT NULL CONSTRAINT pk_delivery PRIMARY KEY,
    ticket      varchar(20) NOT NULL CONSTRAINT uq_delivery_ticket UNIQUE,
    bin_id      int         NOT NULL,
    tonnes      int         NOT NULL
);
GO
CREATE NONCLUSTERED COLUMNSTORE INDEX cs_delivery ON silo.delivery (bin_id, tonnes);
