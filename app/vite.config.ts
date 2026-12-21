import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  // @powersync/web ships web workers and WebAssembly: don't pre-bundle it, and build the workers as ES modules.
  optimizeDeps: { exclude: ['@powersync/web'] },
  worker: { format: 'es' },
})
