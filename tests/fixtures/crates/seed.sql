-- Seed for tests/fixtures/crates. Two invented items, one with its sku and title at their full lengths; the runs send the
-- JSON that reaches the other edges.
INSERT crate.item (sku, title) VALUES
    ('BOX-S', N'Small box'),
    ('BOX-LLLLLLLLLLLLLLLL', N'Long sku box, title at its full length..');
