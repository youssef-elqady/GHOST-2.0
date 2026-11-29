'use client'

import { useEffect, useState } from 'react'
import { Cookie, CupSoda, Package, Sandwich, Candy } from 'lucide-react'
import { fetchProductImage, listProductImages } from '@/lib/ghost-api'

/** Loads the list of products that have a photo once, then each photo once per version. Photos are small and cached by the browser. */
export function useProductImages(token: string, reloadKey = 0) {
  const [urls, setUrls] = useState<Record<string, string>>({})
  useEffect(() => {
    let cancelled = false
    const made: string[] = []
    listProductImages(token).then(async (list) => {
      const entries = await Promise.all(list.map(async (i) => {
        const blob = await fetchProductImage(token, i.productId).catch(() => null)
        if (!blob) return null
        const url = URL.createObjectURL(blob); made.push(url)
        return [i.productId, url] as const
      }))
      if (!cancelled) setUrls(Object.fromEntries(entries.filter((e): e is readonly [string, string] => e !== null)))
    }).catch(() => undefined)
    return () => { cancelled = true; made.forEach((u) => URL.revokeObjectURL(u)) }
  }, [token, reloadKey])
  return urls
}

function iconFor(category: string, name: string, size: number) {
  const text = `${category} ${name}`
  if (/مشروب|عصير|بيبسي|كولا|مياه|ماء|شاي|قهوة|نسكافيه/.test(text)) return <CupSoda size={size} />
  if (/سناك|شيبسي|بسكويت|كيك|معمول/.test(text)) return <Cookie size={size} />
  if (/حلو|شوكولاتة|شوكولا|كاندي/.test(text)) return <Candy size={size} />
  if (/ساندوتش|وجبة|طعام|أكل/.test(text)) return <Sandwich size={size} />
  return <Package size={size} />
}

export function ProductThumb({ url, category, name, size = 56 }: { url?: string; category: string; name: string; size?: number }) {
  // Photos are blob URLs made from the authenticated API, so next/image cannot optimise them.
  // eslint-disable-next-line @next/next/no-img-element
  if (url) return <img className="product-thumb" src={url} alt="" width={size} height={size} loading="lazy" />
  return <span className="product-thumb is-icon" style={{ width: size, height: size }} aria-hidden="true">{iconFor(category, name, Math.round(size * 0.5))}</span>
}
