/** The API on this computer. */
export const API_URL = 'http://localhost:8081'

/** A 4xx or 5xx from the API, with its `error` text. */
export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

export interface Product {
  id: string
  sku: string
  name: string
  price: number
}

export interface Sale {
  id: string
  terminal_id: string
  sold_at: string
  total: number
  kind: 'sale' | 'refund'
  original_sale_id: string | null
  items: number
  refunded: boolean
}

/** A sale or refund for POST /api/sales. */
export interface NewSale {
  kind: 'sale' | 'refund'
  total: number
  original_sale_id: string | null
  lines: { product_id: string; qty: number; unit_price: number }[]
}

/** Every call to the API. Network errors and timeouts propagate as they are. */
class Api {
  private cachedToken?: string

  /** The terminal makes up its ID on first launch and keeps it. */
  terminalId(): string {
    let id = localStorage.getItem('terminal_id')
    if (!id) {
      id = 'terminal-' + Math.floor(Math.random() * 0x10000).toString(16).padStart(4, '0')
      localStorage.setItem('terminal_id', id)
    }
    return id
  }

  /** The API's token, fetched on first use and kept in memory. */
  async token(): Promise<string> {
    this.cachedToken ??= await this.fetchToken()
    return this.cachedToken
  }

  clearToken() {
    this.cachedToken = undefined
  }

  private async fetchToken(): Promise<string> {
    const res = await this.request('POST', '/api/auth/token', { terminal_id: this.terminalId() })
    return res.token
  }

  getProducts(): Promise<Product[]> {
    return this.send('GET', '/api/products')
  }

  getSales(): Promise<Sale[]> {
    return this.send('GET', '/api/sales')
  }

  async postSale(sale: NewSale): Promise<void> {
    await this.send('POST', '/api/sales', sale)
  }

  /** Sends a request with the token. On 401, fetches a new token and retries once. */
  private async send(method: string, path: string, body?: unknown) {
    try {
      return await this.request(method, path, body, await this.token())
    } catch (e) {
      if (!(e instanceof ApiError && e.status === 401)) throw e
      this.clearToken()
      return this.request(method, path, body, await this.token())
    }
  }

  private async request(method: string, path: string, body?: unknown, token?: string) {
    const res = await fetch(API_URL + path, {
      method,
      headers: { 'content-type': 'application/json', ...(token && { authorization: `Bearer ${token}` }) },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(10_000),
    })
    const json = await res.json().catch(() => null) // e.g. an empty body, or a proxy's HTML error page
    if (!res.ok) throw new ApiError(res.status, json?.error ?? `HTTP ${res.status}`)
    return json
  }
}

export const api = new Api()
