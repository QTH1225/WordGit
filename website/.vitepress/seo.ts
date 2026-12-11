import fs from 'node:fs'
import path from 'node:path'
import type { HeadConfig, PageData, SiteConfig, TransformContext, TransformPageContext } from 'vitepress'
import { FALLBACK_VERSION, REPO } from './theme/releases'

const GITHUB_URL = `https://github.com/${REPO}`

const BASE_KEYWORDS_ZH = [
  'WordGit',
  'Word Git',
  'WPS Git',
  'Word版本管理',
  'Word版本控制',
  '论文版本管理',
  'docx版本控制',
  '导师返稿合并',
  'Word修订合并',
  'AI提交摘要',
  '多文档项目管理',
  'OfficeTab文档标签',
]

const BASE_KEYWORDS_EN = [
  'WordGit',
  'Git for Word',
  'Word version control',
  'WPS Writer Git',
  'docx version control',
  'thesis version control',
  'merge tracked changes',
  'reviewer feedback merge',
  'AI commit summary',
  'Word add-in',
]

export function resolveSiteUrl(pagesUrl: string | undefined, base: string): string {
  const origin = pagesUrl ? new URL(pagesUrl).origin : 'https://wordgit.cn'
  const normalizedBase = base.startsWith('/') ? base : `/${base}`
  const withTrailing = normalizedBase.endsWith('/') ? normalizedBase : `${normalizedBase}/`
  return `${origin}${withTrailing}`
}

export function toCleanRoute(relativePath: string): string {
  const normalized = relativePath.replace(/\\/g, '/')
  return normalized.replace(/(^|\/)index\.md$/, '$1').replace(/\.md$/, '')
}

function cleanMarkdownLine(line: string): string {
  return line
    .replace(/&#8288;/g, '')
    .replace(/&nbsp;/g, ' ')
    .replace(/&amp;/g, '&')
    .replace(/^>\s*/, '')
    .replace(/^(\s*[-*+]|\s*\d+\.)\s+/, '')
    .replace(/!\[([^\]]*)\]\([^)]+\)/g, '$1')
    .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
    .replace(/\*\*([^*]+)\*\*/g, '$1')
    .replace(/__([^_]+)__/g, '$1')
    .replace(/\*([^*]+)\*/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/<[^>]+>/g, '')
    .replace(/\{#[a-z0-9-_]+\}/gi, '')
    .replace(/"/g, "'")
    .replace(/\s+/g, ' ')
    .trim()
}

export function extractMarkdownDescription(rawMarkdown: string, isEn: boolean): string {
  const withoutBom = rawMarkdown.replace(/^\uFEFF/, '')
  const withoutFrontmatter = withoutBom.replace(/^---\r?\n[\s\S]*?\r?\n---\r?\n*/, '')
  const withoutCode = withoutFrontmatter
    .replace(/```[\s\S]*?```/g, '\n')
    .replace(/~~~[\s\S]*?~~~/g, '\n')
    .replace(/<!--[\s\S]*?-->/g, '')

  const collected: string[] = []
  let totalLen = 0
  const minTarget = isEn ? 105 : 65
  const maxLen = isEn ? 160 : 120

  for (const rawLine of withoutCode.split(/\r?\n/)) {
    const trimmed = rawLine.trim()
    if (!trimmed) {
      if (totalLen >= minTarget) break
      continue
    }
    if (
      /^#{1,6}\s/.test(trimmed) ||
      /^:::/.test(trimmed) ||
      /^\|/.test(trimmed) ||
      /^[-*_]{3,}\s*$/.test(trimmed) ||
      /^!\[.*\]\(.*\)\s*$/.test(trimmed) ||
      /^<[A-Z][A-Za-z0-9]*\b/.test(trimmed) ||
      /^<\/?[a-z]+\b[^>]*>$/i.test(trimmed)
    ) {
      continue
    }
    const cleaned = cleanMarkdownLine(trimmed)
    if (!cleaned || cleaned.length < (isEn ? 16 : 8)) continue
    collected.push(cleaned)
    totalLen += cleaned.length
    if (totalLen >= minTarget) break
  }

  const combined = collected.join(' ').replace(/\s+/g, ' ').trim()
  if (!combined) return ''
  if (combined.length <= maxLen) return combined

  if (isEn) {
    const slice = combined.slice(0, maxLen - 1)
    const lastSpace = slice.lastIndexOf(' ')
    return `${(lastSpace > 80 ? slice.slice(0, lastSpace) : slice).replace(/[.,;:!\-\s]+$/, '')}…`
  }
  return `${combined.slice(0, maxLen - 1).replace(/[，、。；：！\-\s]+$/, '')}…`
}

export function enrichPageData(pageData: PageData, ctx: TransformPageContext): void {
  const relativePath = pageData.relativePath.replace(/\\/g, '/')
  if (relativePath === '404.md') return
  const isEn = relativePath.startsWith('en/')

  const existing = (pageData.frontmatter?.description || pageData.description || '').trim()
  if (existing) {
    const sanitized = existing.replace(/"/g, "'").replace(/\s+/g, ' ')
    pageData.description = sanitized
    return
  }

  const fullPath = path.join(ctx.siteConfig.srcDir, relativePath)
  if (!fs.existsSync(fullPath)) return
  try {
    const raw = fs.readFileSync(fullPath, 'utf8')
    const extracted = extractMarkdownDescription(raw, isEn)
    if (extracted) {
      pageData.description = extracted
    }
  } catch {
    // Keep site-level fallback description on any unexpected read failure.
  }
}

function sectionInfo(cleanRoute: string, isEn: boolean, siteUrl: string): { name: string; itemUrl: string } | null {
  const localRoute = isEn ? cleanRoute.replace(/^en\//, '') : cleanRoute
  if (localRoute.startsWith('guide/')) {
    return {
      name: isEn ? 'User Guide' : '使用指南',
      itemUrl: isEn ? `${siteUrl}en/guide/what-is-wordgit` : `${siteUrl}guide/what-is-wordgit`,
    }
  }
  if (localRoute.startsWith('reference/')) {
    return {
      name: isEn ? 'Reference' : '参考与排障',
      itemUrl: isEn ? `${siteUrl}en/reference/ribbon` : `${siteUrl}reference/ribbon`,
    }
  }
  return null
}

function serializeJsonLd(payload: Record<string, unknown>): string {
  return JSON.stringify(payload).replace(/</g, '\\u003c')
}

export function buildSeoHead(ctx: TransformContext, siteUrl: string): HeadConfig[] {
  const relativePath = ctx.pageData.relativePath.replace(/\\/g, '/')
  if (ctx.page === '404.md' || relativePath === '404.md') {
    return [['meta', { name: 'robots', content: 'noindex, nofollow' }]]
  }

  const isEn = relativePath.startsWith('en/')
  const isHome = relativePath === 'index.md' || relativePath === 'en/index.md'
  const cleanRoute = toCleanRoute(relativePath)
  const canonicalUrl = `${siteUrl}${cleanRoute}`

  const zhRel = isEn ? relativePath.slice(3) : relativePath
  const enRel = isEn ? relativePath : `en/${relativePath}`
  const hasZh = fs.existsSync(path.join(ctx.siteConfig.srcDir, zhRel))
  const hasEn = fs.existsSync(path.join(ctx.siteConfig.srcDir, enRel))
  const zhUrl = `${siteUrl}${toCleanRoute(zhRel)}`
  const enUrl = `${siteUrl}${toCleanRoute(enRel)}`

  const ogImage = isEn ? `${siteUrl}images/og-card-en.png` : `${siteUrl}images/og-card.png`
  const screenshotImage = `${siteUrl}images/dark/word-overview.png`
  const logoImage = `${siteUrl}logo-mark.png`
  const ogImageAlt = isEn
    ? 'WordGit — Real Git, Right Inside Word & WPS'
    : 'WordGit — 把 Git 真正带进 Word 与 WPS'

  const pageHeading = (ctx.pageData.title || 'WordGit').trim()
  const keywordsList = isEn
    ? isHome
      ? BASE_KEYWORDS_EN
      : [pageHeading, ...BASE_KEYWORDS_EN]
    : isHome
      ? BASE_KEYWORDS_ZH
      : [pageHeading, ...BASE_KEYWORDS_ZH]
  const uniqueKeywords = Array.from(new Set(keywordsList.filter(Boolean))).join(', ')

  const tags: HeadConfig[] = [
    ['link', { rel: 'canonical', href: canonicalUrl }],
  ]

  if (hasZh) {
    tags.push(['link', { rel: 'alternate', hreflang: 'zh-CN', href: zhUrl }])
    tags.push(['link', { rel: 'alternate', hreflang: 'x-default', href: zhUrl }])
  }
  if (hasEn) {
    tags.push(['link', { rel: 'alternate', hreflang: 'en-US', href: enUrl }])
    tags.push(['link', { rel: 'alternate', hreflang: 'en', href: enUrl }])
  }

  tags.push(
    ['meta', { name: 'robots', content: 'index, follow, max-image-preview:large, max-snippet:-1, max-video-preview:-1' }],
    ['meta', { name: 'author', content: 'QTH1225' }],
    ['meta', { name: 'keywords', content: uniqueKeywords }],
    ['meta', { property: 'og:type', content: isHome ? 'website' : 'article' }],
    ['meta', { property: 'og:site_name', content: 'WordGit' }],
    ['meta', { property: 'og:locale', content: isEn ? 'en_US' : 'zh_CN' }],
    ['meta', { property: 'og:locale:alternate', content: isEn ? 'zh_CN' : 'en_US' }],
    ['meta', { property: 'og:title', content: ctx.title }],
    ['meta', { property: 'og:description', content: ctx.description }],
    ['meta', { property: 'og:url', content: canonicalUrl }],
    ['meta', { property: 'og:image', content: ogImage }],
    ['meta', { property: 'og:image:type', content: 'image/png' }],
    ['meta', { property: 'og:image:width', content: '1200' }],
    ['meta', { property: 'og:image:height', content: '630' }],
    ['meta', { property: 'og:image:alt', content: ogImageAlt }],
    ['meta', { name: 'twitter:card', content: 'summary_large_image' }],
    ['meta', { name: 'twitter:title', content: ctx.title }],
    ['meta', { name: 'twitter:description', content: ctx.description }],
    ['meta', { name: 'twitter:image', content: ogImage }],
    ['meta', { name: 'twitter:image:alt', content: ogImageAlt }],
  )

  const homeUrl = isEn ? `${siteUrl}en/` : siteUrl
  const installUrl = isEn ? `${siteUrl}en/guide/installation` : `${siteUrl}guide/installation`

  const jsonLd = isHome
    ? {
        '@context': 'https://schema.org',
        '@graph': [
          {
            '@type': 'WebSite',
            '@id': `${siteUrl}#website`,
            name: 'WordGit',
            alternateName: isEn ? 'WordGit: Git your Word' : 'WordGit：Git your Word',
            url: homeUrl,
            inLanguage: isEn ? 'en-US' : 'zh-CN',
            publisher: {
              '@type': 'Person',
              name: 'QTH1225',
              url: GITHUB_URL,
            },
          },
          {
            '@type': 'SoftwareApplication',
            '@id': `${siteUrl}#software`,
            name: 'WordGit',
            headline: ctx.title,
            description: ctx.description,
            url: homeUrl,
            downloadUrl: installUrl,
            installUrl,
            softwareVersion: FALLBACK_VERSION,
            applicationCategory: 'BusinessApplication',
            applicationSubCategory: 'Document Version Control Add-in',
            operatingSystem: 'Windows 10, Windows 11, Linux x86_64, macOS 12+',
            isAccessibleForFree: true,
            license: 'https://spdx.org/licenses/GPL-3.0-only.html',
            codeRepository: GITHUB_URL,
            image: ogImage,
            screenshot: screenshotImage,
            inLanguage: ['zh-CN', 'en-US'],
            author: {
              '@type': 'Person',
              name: 'QTH1225',
              url: 'https://github.com/QTH1225',
            },
            offers: {
              '@type': 'Offer',
              price: '0',
              priceCurrency: 'USD',
            },
          },
        ],
      }
    : (() => {
        const sec = sectionInfo(cleanRoute, isEn, siteUrl)
        const breadcrumbItems: Array<Record<string, unknown>> = [
          {
            '@type': 'ListItem',
            position: 1,
            name: 'WordGit',
            item: homeUrl,
          },
        ]
        if (sec) {
          breadcrumbItems.push({
            '@type': 'ListItem',
            position: 2,
            name: sec.name,
            item: sec.itemUrl,
          })
        }
        breadcrumbItems.push({
          '@type': 'ListItem',
          position: breadcrumbItems.length + 1,
          name: pageHeading,
          item: canonicalUrl,
        })
        const isAbout = relativePath === 'about.md' || relativePath === 'en/about.md'
        return {
          '@context': 'https://schema.org',
          '@graph': [
            {
              '@type': 'BreadcrumbList',
              itemListElement: breadcrumbItems,
            },
            {
              '@type': isAbout ? 'AboutPage' : 'TechArticle',
              headline: pageHeading,
              description: ctx.description,
              url: canonicalUrl,
              image: ogImage,
              inLanguage: isEn ? 'en-US' : 'zh-CN',
              author: {
                '@type': 'Person',
                name: 'QTH1225',
                url: 'https://github.com/QTH1225',
              },
              isPartOf: {
                '@id': `${siteUrl}#website`,
              },
            },
          ],
        }
      })()

  tags.push(['script', { type: 'application/ld+json' }, serializeJsonLd(jsonLd)])
  return tags
}

export function writeRobotsTxt(siteConfig: SiteConfig, siteUrl: string): void {
  const content = `User-agent: *\nAllow: /\n\nSitemap: ${siteUrl}sitemap.xml\n`
  fs.writeFileSync(path.join(siteConfig.outDir, 'robots.txt'), content, 'utf8')
}
