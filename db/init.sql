-- Creates the API's login and the `pos` database: its tables, seed data and the API's user.
-- db-init runs it on every `docker compose up`; it does nothing if `pos` already exists.
-- sqlcmd passes the API's password: sqlcmd ... -v POS_API_PASSWORD="..." -i db/init.sql
-- DATETIME2 columns hold UTC.

-- The API's own login. It gets read and write on `pos` below, and nothing else;
-- sa is only for setup and the back office.
IF SUSER_ID(N'pos_api') IS NULL
  CREATE LOGIN pos_api WITH PASSWORD = N'$(POS_API_PASSWORD)', CHECK_POLICY = ON;
GO

IF DB_ID(N'pos') IS NOT NULL
BEGIN
  PRINT 'Database pos already exists: nothing to do.';
  SET NOEXEC ON; -- skip the rest of the script
END
GO

CREATE DATABASE pos;
GO

USE pos;
GO

CREATE TABLE products (
  id     UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
  sku    NVARCHAR(32)     NOT NULL UNIQUE,
  name   NVARCHAR(200)    NOT NULL,
  price  DECIMAL(10,2)    NOT NULL,
  active BIT              NOT NULL DEFAULT 1
);

-- A sale or a refund. A refund points at the sale it refunds and has no lines.
CREATE TABLE sales (
  id               UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
  store_id         UNIQUEIDENTIFIER NOT NULL,
  terminal_id      NVARCHAR(64)     NOT NULL,
  sold_at          DATETIME2(3)     NOT NULL DEFAULT SYSUTCDATETIME(),
  total            DECIMAL(10,2)    NOT NULL,
  kind             NVARCHAR(10)     NOT NULL CHECK (kind IN (N'sale', N'refund')),
  original_sale_id UNIQUEIDENTIFIER NULL,
  INDEX ix_sales_store_sold (store_id, sold_at),
  INDEX ix_sales_original (original_sale_id)
);

-- store_id is repeated here so reports by store don't need a join.
CREATE TABLE sale_lines (
  id         UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
  sale_id    UNIQUEIDENTIFIER NOT NULL,
  store_id   UNIQUEIDENTIFIER NOT NULL,
  product_id UNIQUEIDENTIFIER NOT NULL,
  qty        INT              NOT NULL,
  unit_price DECIMAL(10,2)    NOT NULL, -- the price at the time of the sale
  INDEX ix_sale_lines_sale (sale_id)
);

INSERT INTO products (sku, name, price) VALUES
  (N'LATTE', N'Latte', 4.50),
  (N'CAPP', N'Cappuccino', 4.25),
  (N'ESP', N'Espresso', 3.00),
  (N'DRIP', N'Drip coffee', 2.75),
  (N'CROIS', N'Croissant', 3.50),
  (N'MUFFIN', N'Blueberry muffin', 3.25),
  (N'BAGEL', N'Bagel', 2.95),
  (N'OJ', N'Orange juice', 3.95);
GO

-- The API's user in `pos`.
CREATE USER pos_api FOR LOGIN pos_api;
ALTER ROLE db_datareader ADD MEMBER pos_api;
ALTER ROLE db_datawriter ADD MEMBER pos_api;
GO
