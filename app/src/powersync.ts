import { PowerSyncDatabase, WASQLiteVFS, type Authenticator } from '@powersync/web'
import { api } from './api'
import { AppSchema } from './schema'
import { uploadSale } from './uploader'

/** The PowerSync Service on this computer. No trailing slash. */
export const POWERSYNC_URL = 'http://localhost:8090'

export const db = new PowerSyncDatabase({
  schema: AppSchema,
  // SQLite in the browser's origin private file system (OPFS). This VFS works across tabs on every major browser,
  // Safari included. Not vfs: 'auto': where OPFS isn't available, 'auto' falls back to an in-memory database,
  // and sales rung up then would be gone after a reload.
  database: { dbFilename: 'pos.db', vfs: WASQLiteVFS.OPFSCoopSyncVFS },
})

/** Gives PowerSync the API's own token. The PowerSync Service checks it against the API's JWKS. */
const authenticator: Authenticator = {
  // Cached in `api`: calls the API on first use and after invalidateCredentials().
  resolveCredentials: () => api.token(),
  // The client SDK calls this when the token is about to expire, or the PowerSync Service rejected it.
  invalidateCredentials: () => api.clearToken(),
}

export function startSync() {
  // Production: ask for persistent storage, so the browser doesn't evict queued sales under storage pressure.
  navigator.storage.persist()
  // Works offline too. The client SDK keeps retrying in the background, so don't wait for it.
  // Production: on a first visit with no network, the catalog is empty until the first sync.
  // Await db.waitForFirstSync(), or show a syncing state until status.hasSynced is true.
  db.connect({ powerSyncEndpoint: POWERSYNC_URL, authenticator, upload: uploadSale })
    .catch((e) => console.warn('PowerSync connect', e))
}
