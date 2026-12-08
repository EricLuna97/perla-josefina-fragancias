import { PRODUCT_IMAGE_HASHES, BUILD_HASH } from 'virtual:product-image-hashes';

/**
 * Agrega un parámetro de versión (?v=<hash>) basado en el contenido real del archivo
 * a las imágenes locales de /productos/ para forzar la actualización en navegadores
 * que tenían versiones anteriores cacheadas.
 */
export function getVersionedImageUrl(imageUrl) {
  if (!imageUrl || typeof imageUrl !== 'string') return imageUrl;

  if (!imageUrl.startsWith('/productos/') || imageUrl.includes('?v=')) {
    return imageUrl;
  }

  const hash = PRODUCT_IMAGE_HASHES[imageUrl] || BUILD_HASH;
  if (!hash) return imageUrl;

  const separator = imageUrl.includes('?') ? '&' : '?';
  return `${imageUrl}${separator}v=${hash}`;
}
