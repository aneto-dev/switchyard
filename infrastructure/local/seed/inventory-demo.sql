-- Synthetic demo stock for every SKU in catalogue-demo.sql.
-- Only missing SKUs are inserted. Existing rows are left alone so re-running during a demo
-- cannot reset on-hand stock underneath live reservations.

INSERT INTO inventory.stock_items (sku_code, on_hand_quantity, reserved_quantity) VALUES
    ('BIKE-001', 8, 0),
    ('BIKE-001-56', 8, 0),
    -- Deliberately short so the demo can show a stock rejection and its compensation.
    ('BIKE-001-58', 2, 0),
    ('BIKE-002', 6, 0),
    ('BIKE-002-56', 6, 0),
    ('HELMET-001', 25, 0),
    ('HELMET-001-L', 25, 0),
    ('LIGHT-001', 40, 0),
    ('JERSEY-001-S', 30, 0),
    ('JERSEY-001-M', 30, 0),
    ('JERSEY-001-L', 30, 0),
    ('PUMP-001', 20, 0)
ON CONFLICT (sku_code) DO NOTHING;
