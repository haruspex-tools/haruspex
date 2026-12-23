CREATE TABLE inn.stay (
    guest_id int NOT NULL CONSTRAINT fk_stay_guest REFERENCES inn.guest (id),
    room varchar(10) NOT NULL,
    nights int NOT NULL,
    comment nvarchar(20) NULL,
    CONSTRAINT pk_stay PRIMARY KEY (guest_id, room)
);
