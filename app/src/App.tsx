import { useEffect, useState } from 'react'
import { api, ApiError, type NewSale, type Product, type Sale } from './api'

const UNREACHABLE = "Couldn't reach the server. Check your connection and try again."

export default function App() {
  const terminalId = api.terminalId()
  const [products, setProducts] = useState<Product[]>([])
  const [sales, setSales] = useState<Sale[]>([])
  const [cart, setCart] = useState<Product[]>([])
  const [banner, setBanner] = useState<string | null>(null)

  /** Shows what the API returns now. Runs on start, after each write, and on Refresh. No polling. */
  async function load() {
    try {
      setProducts(await api.getProducts())
      setSales(await api.getSales())
    } catch (e) {
      setBanner(errorText(e))
    }
  }

  useEffect(() => {
    load()
  }, [])

  /** Sends a write. No network, a timeout or a 5xx: the banner, and nothing changes (the cart stays). */
  async function send(sale: NewSale) {
    try {
      await api.postSale(sale)
    } catch (e) {
      setBanner(errorText(e))
      if (e instanceof ApiError && e.status < 500) await load() // a 4xx: the server's error, then what's true now
      return false
    }
    await load()
    return true
  }

  async function charge() {
    const sale: NewSale = {
      kind: 'sale',
      total: totalCents(cart) / 100,
      original_sale_id: null,
      lines: grouped(cart).map(([p, qty]) => ({ product_id: p.id, qty, unit_price: p.price })),
    }
    if (await send(sale)) setCart([])
  }

  function refund(sale: Sale) {
    send({ kind: 'refund', total: sale.total, original_sale_id: sale.id, lines: [] })
  }

  return (
    <div className="page">
      <header>
        <div className="grow">
          <h1>Register</h1>
          <div className="small">{terminalId}</div>
        </div>
        <button data-testid="refresh" className="outlined" onClick={load}>
          Refresh
        </button>
      </header>
      <main>
        {banner && <Banner text={banner} onDismiss={() => setBanner(null)} />}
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

/** A 4xx shows the server's error text. No network, a timeout or a 5xx: the server is unreachable. */
function errorText(e: unknown) {
  return e instanceof ApiError && e.status < 500 ? e.message : UNREACHABLE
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
