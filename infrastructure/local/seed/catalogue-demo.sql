-- Synthetic demo catalogue for local development and the public demo.
-- Safe to run repeatedly: rows use fixed IDs and are upserted.

BEGIN;

INSERT INTO catalogue.products (id, slug, name, description, is_published) VALUES
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000001', 'road-bike', 'Road Bike',
     'Lightweight aluminium road bike with carbon fork and 2x11 drivetrain.', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000002', 'gravel-bike', 'Gravel Bike',
     'Steel gravel frame with wide tyre clearance and flared bars.', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000003', 'helmet', 'Helmet',
     'Ventilated road helmet with rear fit dial.', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000004', 'light-set', 'Light Set',
     'USB-rechargeable front and rear lights.', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000005', 'cycling-jersey', 'Cycling Jersey',
     'Short-sleeve jersey with three rear pockets.', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-1a0000000006', 'floor-pump', 'Floor Pump',
     'Track pump with gauge and Presta/Schrader head.', TRUE)
ON CONFLICT (id) DO UPDATE SET
    slug = EXCLUDED.slug,
    name = EXCLUDED.name,
    description = EXCLUDED.description,
    is_published = EXCLUDED.is_published;

-- BIKE-001 and HELMET-001 match the SKUs used across the existing ordering tests.
INSERT INTO catalogue.product_variants
    (id, product_id, position, sku_code, name, unit_price_amount, currency, is_active) VALUES
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000001', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000001', 0, 'BIKE-001', '54 cm', 1299.99, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000002', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000001', 1, 'BIKE-001-56', '56 cm', 1299.99, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000003', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000001', 2, 'BIKE-001-58', '58 cm', 1349.99, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000004', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000002', 0, 'BIKE-002', '52 cm', 1549.00, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000005', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000002', 1, 'BIKE-002-56', '56 cm', 1549.00, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000006', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000003', 0, 'HELMET-001', 'Medium', 99.99, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000007', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000003', 1, 'HELMET-001-L', 'Large', 99.99, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000008', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000004', 0, 'LIGHT-001', 'Front and rear', 49.50, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a0000000009', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000005', 0, 'JERSEY-001-S', 'Small', 65.00, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a000000000a', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000005', 1, 'JERSEY-001-M', 'Medium', 65.00, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a000000000b', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000005', 2, 'JERSEY-001-L', 'Large', 65.00, 'GBP', TRUE),
    ('0b1f5c6e-7a2d-4c1e-9f3a-2a000000000c', '0b1f5c6e-7a2d-4c1e-9f3a-1a0000000006', 0, 'PUMP-001', 'Standard', 39.00, 'GBP', TRUE)
ON CONFLICT (id) DO UPDATE SET
    product_id = EXCLUDED.product_id,
    position = EXCLUDED.position,
    sku_code = EXCLUDED.sku_code,
    name = EXCLUDED.name,
    unit_price_amount = EXCLUDED.unit_price_amount,
    currency = EXCLUDED.currency,
    is_active = EXCLUDED.is_active;

COMMIT;
