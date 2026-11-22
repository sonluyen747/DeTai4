CREATE TABLE IF NOT EXISTS menu_items (
  id integer PRIMARY KEY, name text NOT NULL, description text NOT NULL,
  price integer NOT NULL CHECK(price >= 0), category text NOT NULL, icon text NOT NULL
);
CREATE TABLE IF NOT EXISTS orders (
  id uuid PRIMARY KEY, customer_name text NOT NULL,
  status text NOT NULL CHECK(status IN ('Pending','Preparing','Ready','Cancelled')),
  version integer NOT NULL CHECK(version > 0), created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now(), preparing_at timestamptz
);
CREATE TABLE IF NOT EXISTS order_items (
  order_id uuid REFERENCES orders(id), menu_item_id integer REFERENCES menu_items(id),
  name text NOT NULL, unit_price integer NOT NULL CHECK(unit_price >= 0),
  quantity integer NOT NULL CHECK(quantity > 0), PRIMARY KEY(order_id,menu_item_id)
);
CREATE TABLE IF NOT EXISTS outbox_events (
  sequence bigserial PRIMARY KEY, event_id uuid UNIQUE NOT NULL,
  order_id uuid NOT NULL REFERENCES orders(id), status text NOT NULL,
  version integer NOT NULL, occurred_at timestamptz NOT NULL DEFAULT now(),
  published_at timestamptz, UNIQUE(order_id,version)
);
CREATE INDEX IF NOT EXISTS outbox_pending ON outbox_events(sequence) WHERE published_at IS NULL;
CREATE INDEX IF NOT EXISTS orders_newest ON orders(created_at DESC);
INSERT INTO menu_items(id,name,description,price,category,icon) VALUES
 (1,'Cơm gà nướng','Gà nướng mật ong, cơm dẻo và rau theo mùa',55000,'Món chính','🍗'),
 (2,'Bún bò Huế','Nước dùng đậm đà, thịt bò và rau thơm',60000,'Món chính','🍜'),
 (3,'Cơm sườn','Sườn nướng thơm, trứng ốp la và đồ chua',55000,'Món chính','🍛'),
 (4,'Gỏi cuốn','Tôm, rau xanh và bún cuốn bánh tráng',35000,'Ăn nhẹ','🥬'),
 (5,'Khoai tây chiên','Khoai giòn vàng, dùng kèm sốt nhà làm',30000,'Ăn nhẹ','🍟'),
 (6,'Trà đào cam sả','Trà thanh mát với đào, cam và sả',25000,'Đồ uống','🍑')
ON CONFLICT(id) DO NOTHING;
