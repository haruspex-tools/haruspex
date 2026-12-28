CREATE TABLE ferry.crossing (
    crossing_id int NOT NULL PRIMARY KEY,
    call_sign varchar(10) NOT NULL,
    departs datetime2(0) NOT NULL
);
