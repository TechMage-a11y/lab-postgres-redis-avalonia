CREATE TABLE products (
    id         BIGSERIAL PRIMARY KEY,
    name       TEXT NOT NULL,
    category   TEXT NOT NULL,
    price      NUMERIC(12,2) NOT NULL CHECK (price >= 0),
    attributes JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT attributes_is_object CHECK (jsonb_typeof(attributes) = 'object')
);

CREATE INDEX idx_products_attributes ON products USING GIN (attributes);
CREATE INDEX idx_products_category ON products (category);

INSERT INTO products (name, category, price, attributes) VALUES
('Ноутбук ProBook 15', 'Электроника', 89990.00,
 '{"cpu": "Intel Core i5", "ram_gb": 16, "screen": "15.6", "weight_kg": 1.7, "ports": ["USB-C", "HDMI", "USB-A"]}'),
('Кроссовки RunFast', 'Одежда', 6490.00,
 '{"size": 42, "color": "чёрный", "material": "текстиль", "waterproof": false}'),
('Кофемашина Barista', 'Бытовая техника', 24990.00,
 '{"power_w": 1450, "pressure_bar": 15, "capsule_system": "NESPRESSO", "tank_ml": 1200}');