-- prefs is declared to hold an object that allows other keys (haruspex.json), and notes holds JSON that nothing declares.
CREATE TABLE inn.guest (
    id int NOT NULL CONSTRAINT pk_guest PRIMARY KEY,
    phone nvarchar(20) NULL,
    prefs nvarchar(max) NULL,
    notes nvarchar(max) NULL CONSTRAINT ck_guest_notes CHECK (ISJSON(notes) = 1)
);
