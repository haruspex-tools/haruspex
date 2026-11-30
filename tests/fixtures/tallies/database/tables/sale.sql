CREATE TABLE tallies.sale
(
    sale_id     int           NOT NULL PRIMARY KEY,
    customer_id int           NOT NULL,
    amount      decimal(9, 2) NOT NULL,
    note        nvarchar(40)  NULL
);
GO
