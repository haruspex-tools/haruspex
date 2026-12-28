-- Read by an indexed view (views/sale_by_weight.sql), whose index SQL Server may scan for the invoice.
CREATE TABLE silo.sale
(
    sale_id int         NOT NULL CONSTRAINT pk_sale PRIMARY KEY,
    invoice varchar(20) NOT NULL CONSTRAINT uq_sale_invoice UNIQUE,
    tonnes  int         NOT NULL
);
