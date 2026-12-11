export type DetectedOs = 'windows' | 'linux' | 'macos'

export interface ReleaseAsset {
  name: string
  browser_download_url: string
  size: number
  download_count?: number
}

export interface ReleaseEntry {
  tag: string
  version: string
  name: string
  prerelease: boolean
  publishedAt: string
  body: string
  htmlUrl: string
  assets: ReleaseAsset[]
  fromApi: boolean
}

export const REPO = 'QTH1225/WordGit'
export const RELEASES_PAGE = `https://github.com/${REPO}/releases`
export const FALLBACK_VERSION = '0.15.2'
const CACHE_KEY = 'wordgit.gh.releases.v1'
const CACHE_TTL_MS = 5 * 60 * 1000

export function fallbackRelease(version = FALLBACK_VERSION): ReleaseEntry {
  const tag = `v${version}`
  return {
    tag,
    version,
    name: `WordGit ${version}`,
    prerelease: version.includes('-beta.'),
    publishedAt: '',
    body: '',
    htmlUrl: `${RELEASES_PAGE}/tag/${tag}`,
    assets: [],
    fromApi: false,
  }
}

export function detectUserOs(): DetectedOs {
  if (typeof navigator === 'undefined') return 'windows'
  const ua = (navigator.userAgent || '').toLowerCase()
  const platform = (
    (navigator as unknown as { userAgentData?: { platform?: string } }).userAgentData?.platform ||
    navigator.platform ||
    ''
  ).toLowerCase()
  const combined = `${platform} ${ua}`
  if (combined.includes('mac')) return 'macos'
  if (combined.includes('linux') && !combined.includes('android')) return 'linux'
  return 'windows'
}

export function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return ''
  const mb = bytes / (1024 * 1024)
  if (mb >= 1) return `${mb.toFixed(1)} MB`
  return `${Math.max(1, Math.round(bytes / 1024))} KB`
}

export function formatDate(iso: string): string {
  if (!iso) return ''
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return ''
  const y = d.getFullYear()
  const m = String(d.getMonth() + 1).padStart(2, '0')
  const day = String(d.getDate()).padStart(2, '0')
  return `${y}-${m}-${day}`
}

export function expectedAssetFileName(version: string, os: DetectedOs): string {
  if (os === 'macos') return `WordGit-${version}-macos-universal.tar.gz`
  if (os === 'linux') return `WordGit-${version}-linux-x86_64.tar.gz`
  return `WordGit-${version}-Setup.exe`
}

export function resolveAsset(
  release: ReleaseEntry,
  fileName: string
): { fileName: string; url: string; available: boolean; sizeText: string } {
  const fallbackUrl = `${RELEASES_PAGE}/download/${release.tag}/${fileName}`
  if (!release.fromApi) {
    return { fileName, url: fallbackUrl, available: true, sizeText: '' }
  }
  const found = release.assets.find((a) => a.name === fileName)
  if (!found) {
    return { fileName, url: release.htmlUrl, available: false, sizeText: '' }
  }
  return {
    fileName,
    url: found.browser_download_url,
    available: true,
    sizeText: formatBytes(found.size),
  }
}

export function latestStableRelease(list: ReleaseEntry[]): ReleaseEntry {
  return list.find((r) => !r.prerelease) ?? list[0] ?? fallbackRelease()
}

export function osDisplayLabel(os: DetectedOs): string {
  if (os === 'macos') return 'macOS'
  if (os === 'linux') return 'Linux'
  return 'Windows'
}

function parseReleases(raw: unknown): ReleaseEntry[] {
  if (!Array.isArray(raw)) return []
  const parsed: ReleaseEntry[] = []
  for (const item of raw) {
    if (!item || typeof item !== 'object') continue
    const r = item as Record<string, unknown>
    if (r.draft === true) continue
    const tagName = typeof r.tag_name === 'string' ? r.tag_name : ''
    if (!/^v?\d+\.\d+\.\d+/.test(tagName)) continue
    const cleanVersion = tagName.replace(/^v/, '')
    const assetsRaw = Array.isArray(r.assets) ? r.assets : []
    const assets: ReleaseAsset[] = assetsRaw
      .filter(
        (a): a is Record<string, unknown> =>
          !!a && typeof a === 'object' && typeof (a as Record<string, unknown>).name === 'string'
      )
      .map((a) => ({
        name: String(a.name),
        browser_download_url: String(a.browser_download_url || ''),
        size: Number(a.size || 0),
        download_count: Number(a.download_count || 0),
      }))
    parsed.push({
      tag: tagName,
      version: cleanVersion,
      name: typeof r.name === 'string' && r.name.trim() ? r.name : `WordGit ${cleanVersion}`,
      prerelease: Boolean(r.prerelease) || cleanVersion.includes('-beta.'),
      publishedAt: typeof r.published_at === 'string' ? r.published_at : '',
      body: typeof r.body === 'string' ? r.body.trim() : '',
      htmlUrl: typeof r.html_url === 'string' ? r.html_url : `${RELEASES_PAGE}/tag/${tagName}`,
      assets,
      fromApi: true,
    })
  }
  return parsed
}

let inflight: Promise<{ items: ReleaseEntry[]; note: ReleaseNoteKey }> | null = null

/** Keys for the fallback notices returned by fetchGitHubReleases (localized in the components). */
export type ReleaseNoteKey = '' | 'api-error' | 'network-error'

export const RELEASE_NOTES: Record<'zh' | 'en', Record<Exclude<ReleaseNoteKey, ''>, string>> = {
  zh: {
    'api-error': '当前使用默认版本直链；你也可以前往 GitHub Releases 查看全部历史版本。',
    'network-error': '未能实时同步版本列表，已启用 GitHub Release 直链兜底。',
  },
  en: {
    'api-error': 'Showing direct links for the default version; see GitHub Releases for every past release.',
    'network-error': 'Could not load the live release list, so direct GitHub Release links are used as a fallback.',
  },
}

export async function fetchGitHubReleases(): Promise<{ items: ReleaseEntry[]; note: ReleaseNoteKey }> {
  if (typeof window === 'undefined') {
    return { items: [fallbackRelease()], note: '' }
  }
  try {
    const cached = sessionStorage.getItem(CACHE_KEY)
    if (cached) {
      const { at, items } = JSON.parse(cached) as { at: number; items: ReleaseEntry[] }
      if (Date.now() - at < CACHE_TTL_MS && Array.isArray(items) && items.length > 0) {
        return { items, note: '' }
      }
    }
  } catch {
    // ignore storage errors
  }

  if (!inflight) {
    inflight = (async (): Promise<{ items: ReleaseEntry[]; note: ReleaseNoteKey }> => {
      try {
        const response = await fetch(`https://api.github.com/repos/${REPO}/releases?per_page=30`, {
          headers: { Accept: 'application/vnd.github+json' },
        })
        if (!response.ok) {
          return {
            items: [fallbackRelease()],
            note: 'api-error',
          }
        }
        const data: unknown = await response.json()
        const parsed = parseReleases(data)
        if (parsed.length > 0) {
          try {
            sessionStorage.setItem(CACHE_KEY, JSON.stringify({ at: Date.now(), items: parsed }))
          } catch {
            // ignore quota errors
          }
          return { items: parsed, note: '' }
        }
        return { items: [fallbackRelease()], note: '' }
      } catch {
        return {
          items: [fallbackRelease()],
          note: 'network-error',
        }
      } finally {
        inflight = null
      }
    })()
  }
  return inflight
}

export function triggerDirectDownload(url: string, fileName: string) {
  if (typeof document === 'undefined') return
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  link.rel = 'noopener noreferrer'
  link.style.display = 'none'
  document.body.appendChild(link)
  link.click()
  link.remove()
}
