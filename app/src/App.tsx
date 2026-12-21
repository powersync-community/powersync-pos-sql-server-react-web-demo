import { useQuery, useStatus } from '@powersync/react'
import { useState, useSyncExternalStore } from 'react'
import { api } from './api'
import { db } from './powersync'
import { rejections } from './uploader'

interface Product {
  id: string
  sku: string
  name: string
  price: number
}

interface Sale {
  id: string
  terminal_id: string
  sold_at: string
  total: number
  kind: 'sale' | 'refund'
  original_sale_id: string | null
  items: number
  refunded: number
}

/** The same shape as the API's GET /api/sales: the 20 most recent sales and refunds. */
const recentSalesSql = `
SELECT s.id, s.terminal_id, s.sold_at, s.total, s.kind, s.original_sale_id,
       (SELECT COALESCE(SUM(l.qty), 0) FROM sale_lines l WHERE l.sale_id = s.id) AS items,
       EXISTS (SELECT 1 FROM sales r WHERE r.original_sale_id = s.id) AS refunded
FROM sales s ORDER BY s.sold_at DESC LIMIT 20`

/** Now, in UTC, in the format SQL Server's DATETIME2 syncs in, so local and synced sales sort together. */
const nowSql = "strftime('%Y-%m-%dT%H:%M:%f', 'now') || '000000Z'"

export default function App() {
  const terminalId = api.terminalId()
  const [cart, setCart] = useState<Product[]>([])
  // Watched queries: they re-run when a table they read changes, locally or from a sync.
  const { data: products } = useQuery<Product>('SELECT id, sku, name, price FROM products ORDER BY name')
  const { data: sales } = useQuery<Sale>(recentSalesSql)
  const banner = useSyncExternalStore(rejections.subscribe, rejections.get)

  /** Records the sale locally, in one transaction. PowerSync uploads it when it can. */
  async function charge() {
    const items = [...cart]
    await db.writeTransaction(async (tx) => {
      // Upper case: SQL Server's UNIQUEIDENTIFIER syncs back in upper case, and a lower-case ID would come back as a second row.
      const { id: saleId } = await tx.get<{ id: string }>('SELECT upper(uuid()) AS id')
      await tx.execute(
        `INSERT INTO sales (id, terminal_id, sold_at, total, kind) VALUES (?, ?, ${nowSql}, ?, 'sale')`,
        [saleId, terminalId, totalCents(items) / 100],
      )
      for (const [product, qty] of grouped(items)) {
        await tx.execute(
          'INSERT INTO sale_lines (id, sale_id, product_id, qty, unit_price) VALUES (upper(uuid()), ?, ?, ?, ?)',
          [saleId, product.id, qty, product.price],
        )
      }
    })
    setCart([]) // after the commit, so a failed write keeps the cart
  }

  async function refund(sale: Sale) {
    await db.execute(
      `INSERT INTO sales (id, terminal_id, sold_at, total, kind, original_sale_id) VALUES (upper(uuid()), ?, ${nowSql}, ?, 'refund', ?)`,
      [terminalId, sale.total, sale.id],
    )
  }

  return (
    <div className="page">
      <header>
        <div className="grow">
          <h1>Register</h1>
          <div className="small">{terminalId}</div>
          <SyncStatusLine />
        </div>
      </header>
      <main>
        {banner && <Banner text={banner} onDismiss={() => rejections.set(null)} />}
        <section>
          <h2>Catalog</h2>
          <div className="wrap">
            {products.map((p) => (
              <button key={p.id} data-testid={`product-${p.sku}`} className="outlined" onClick={() => setCart((c) => [...c, p])}>
                {p.name} {money(toCents(p.price))}
              </button>
            ))}
          </div>
          <div data-testid="cart" className="card">
            <h2>Cart</h2>
            {cart.length === 0 && <div>Tap a product to add it.</div>}
            {grouped(cart).map(([p, qty]) => (
              <div key={p.id}>{`${qty} × ${p.name}  ${money(toCents(p.price) * qty)}`}</div>
            ))}
            <div className="row">
              <button data-testid="charge" className="filled grow" disabled={cart.length === 0} onClick={charge}>
                Charge {money(totalCents(cart))}
              </button>
              <button data-testid="clear" className="outlined" disabled={cart.length === 0} onClick={() => setCart([])}>
                Clear
              </button>
            </div>
          </div>
        </section>
        <section>
          <h2>Recent sales</h2>
          {sales.map((s) => (
            <SaleRow key={s.id} sale={s} onRefund={() => refund(s)} />
          ))}
        </section>
      </main>
    </div>
  )
}

/** "Offline." / "Offline. Changes pending." / "Changes pending." (connected, but uploads failing), or nothing. */
function SyncStatusLine() {
  const { connected } = useStatus()
  const { data } = useQuery<{ pending: number }>('SELECT EXISTS (SELECT 1 FROM ps_crud) AS pending')
  const pending = data[0]?.pending === 1
  const text = !connected ? (pending ? 'Offline. Changes pending.' : 'Offline.') : pending ? 'Changes pending.' : null
  return text && <div data-testid="sync_status" className="small">{text}</div>
}

/** Money in integer cents, so the cart adds up exactly. */
const toCents = (price: number) => Math.round(price * 100)
const totalCents = (items: Product[]) => grouped(items).reduce((sum, [p, qty]) => sum + toCents(p.price) * qty, 0)
const money = (cents: number) => `$${(cents / 100).toFixed(2)}`

/** Each product with its quantity, in the order first added. */
function grouped(items: Product[]): [Product, number][] {
  const lines = new Map<string, [Product, number]>()
  for (const p of items) lines.set(p.id, [p, (lines.get(p.id)?.[1] ?? 0) + 1])
  return [...lines.values()]
}

const time = (iso: string) => new Date(iso).toLocaleTimeString('en-US', { hour12: false })

function SaleRow({ sale, onRefund }: { sale: Sale; onRefund: () => void }) {
  const short = sale.id.slice(0, 8).toLowerCase()
  const isRefund = sale.kind === 'refund'
  return (
    <div data-testid={`sale-${short}`} className="sale">
      <div className="grow">
        <div>
          {isRefund
            ? `Refund  -${money(toCents(sale.total))}`
            : `${sale.items} ${sale.items === 1 ? 'item' : 'items'}  ${money(toCents(sale.total))}`}
        </div>
        <div className="small">{`${time(sale.sold_at)}  ${sale.terminal_id}`}</div>
      </div>
      {isRefund ? null : sale.refunded ? (
        <span className="small">Refunded</span>
      ) : (
        <button data-testid={`refund-${short}`} className="outlined" onClick={onRefund}>
          Refund
        </button>
      )}
    </div>
  )
}

function Banner({ text, onDismiss }: { text: string; onDismiss: () => void }) {
  return (
    <div data-testid="banner" className="banner" role="alert">
      <span className="grow">{text}</span>
      <button className="text" onClick={onDismiss}>
        Dismiss
      </button>
    </div>
  )
}
