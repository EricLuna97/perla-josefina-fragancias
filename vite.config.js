import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'
import { fileURLToPath } from 'node:url'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'
import tailwindcss from '@tailwindcss/vite'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const VIRTUAL_MODULE_ID = 'virtual:product-image-hashes'
const RESOLVED_VIRTUAL_MODULE_ID = '\0' + VIRTUAL_MODULE_ID

function computeProductImageHashes() {
  const productosDir = path.resolve(__dirname, 'public', 'productos')
  const hashes = {}

  if (fs.existsSync(productosDir)) {
    const files = fs.readdirSync(productosDir).sort()
    for (const file of files) {
      const fullPath = path.join(productosDir, file)
      if (!fs.statSync(fullPath).isFile()) continue
      const content = fs.readFileSync(fullPath)
      hashes[`/productos/${file}`] = crypto
        .createHash('md5')
        .update(content)
        .digest('hex')
        .slice(0, 8)
    }
  }

  const buildHash = crypto
    .createHash('md5')
    .update(JSON.stringify(hashes))
    .digest('hex')
    .slice(0, 8)

  return { hashes, buildHash }
}

function productImageVersioningPlugin() {
  return {
    name: 'product-image-versioning',
    resolveId(id) {
      if (id === VIRTUAL_MODULE_ID) {
        return RESOLVED_VIRTUAL_MODULE_ID
      }
    },
    load(id) {
      if (id === RESOLVED_VIRTUAL_MODULE_ID) {
        const { hashes, buildHash } = computeProductImageHashes()
        return [
          `export const PRODUCT_IMAGE_HASHES = ${JSON.stringify(hashes)};`,
          `export const BUILD_HASH = ${JSON.stringify(buildHash)};`,
        ].join('\n')
      }
    },
  }
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    productImageVersioningPlugin(),
  ],
})
