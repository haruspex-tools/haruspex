-- One sale of a bicycle workshop: where, in which year and for how much. The region and the year may be unknown.
CREATE TABLE tally.sale
(
    sale_id  int           NOT NULL CONSTRAINT pk_sale PRIMARY KEY,
    region   varchar(10)   NULL,
    sold_in  int           NULL,
    amount   decimal(9, 2) NOT NULL,
    units    int           NOT NULL,
    price    money         NOT NULL,
    weight   float         NOT NULL,
    sold_on  date          NOT NULL
);
