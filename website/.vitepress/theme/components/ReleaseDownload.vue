<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { withBase } from 'vitepress'

const props = withDefaults(
  defineProps<{
    compact?: boolean
  }>(),
  {
    compact: false,
  }
)

interface ReleaseAsset {
  name: string
  browser_download_url: string
  size: number
  download_count?: number
}

interface ReleaseEntry {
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

type OsId = 'windows' | 'windows-wps' | 'linux' | 'macos'

const REPO = 'QTH1225/WordGit'
const RELEASES_PAGE = `https://github.com/${REPO}/releases`
const FALLBACK_VERSION = '0.14.0'

function fallbackRelease(version = FALLBACK_VERSION): ReleaseEntry {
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

const releases = ref<ReleaseEntry[]>([fallbackRelease()])
const selectedTag = ref(`v${FALLBACK_VERSION}`)
const detectedOs = ref<'windows' | 'linux' | 'macos'>('windows')
const activeGuideOs = ref<OsId>('windows')
const loadingApi = ref(false)
const apiNote = ref('')
const notesOpen = ref(false)
const copiedKey = ref('')

const stableReleases = computed(() => releases.value.filter((r) => !r.prerelease))
const betaReleases = computed(() => releases.value.filter((r) => r.prerelease))

const currentRelease = computed<ReleaseEntry>(() => {
  return releases.value.find((r) => r.tag === selectedTag.value) ?? releases.value[0] ?? fallbackRelease()
})

const ver = computed(() => currentRelease.value.version)
const tag = computed(() => currentRelease.value.tag)

function assetInfo(fileName: string): {
  url: string
  available: boolean
  sizeText: string
} {
  const rel = currentRelease.value
  const fallbackUrl = `${RELEASES_PAGE}/download/${rel.tag}/${fileName}`
  if (!rel.fromApi) {
    return { url: fallbackUrl, available: true, sizeText: '' }
  }
  const found = rel.assets.find((a) => a.name === fileName)
  if (!found) {
    return { url: rel.htmlUrl, available: false, sizeText: '' }
  }
  return {
    url: found.browser_download_url,
    available: true,
    sizeText: formatBytes(found.size),
  }
}

function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return ''
  const mb = bytes / (1024 * 1024)
  if (mb >= 1) return `${mb.toFixed(1)} MB`
  return `${Math.max(1, Math.round(bytes / 1024))} KB`
}

function formatDate(iso: string): string {
  if (!iso) return ''
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return ''
  const y = d.getFullYear()
  const m = String(d.getMonth() + 1).padStart(2, '0')
  const day = String(d.getDate()).padStart(2, '0')
  return `${y}-${m}-${day}`
}

const packages = computed(() => {
  const v = ver.value
  const setupName = `WordGit-${v}-Setup.exe`
  const winZipName = `WordGit-${v}-windows.zip`
  const linuxName = `WordGit-${v}-linux-x86_64.tar.gz`
  const macName = `WordGit-${v}-macos-universal.tar.gz`
  const sumsName = 'SHA256SUMS.txt'

  return {
    setup: { id: 'windows' as OsId, fileName: setupName, ...assetInfo(setupName) },
    winZip: { id: 'windows-wps' as OsId, fileName: winZipName, ...assetInfo(winZipName) },
    linux: { id: 'linux' as OsId, fileName: linuxName, ...assetInfo(linuxName) },
    macos: { id: 'macos' as OsId, fileName: macName, ...assetInfo(macName) },
    sums: { fileName: sumsName, ...assetInfo(sumsName) },
  }
})

const recommended = computed(() => {
  const p = packages.value
  if (detectedOs.value === 'macos') {
    return {
      osLabel: 'macOS（Apple Silicon / Intel）',
      editorLabel: 'WPS Office for Mac',
      pkg: p.macos,
      fallbackGuide: '#3-linux-与-macos-安装-wps-文字',
    }
  }
  if (detectedOs.value === 'linux') {
    return {
      osLabel: 'Linux x86_64',
      editorLabel: 'WPS 文字个人版 12.1+',
      pkg: p.linux,
      fallbackGuide: '#3-linux-与-macos-安装-wps-文字',
    }
  }
  return {
    osLabel: 'Windows 10 / 11 x64',
    editorLabel: 'Microsoft Word & WPS 文字',
    pkg: p.setup,
    fallbackGuide: '#2-windows-安装-microsoft-word-wps',
  }
})

const quickSteps = computed(() => {
  const v = ver.value
  switch (activeGuideOs.value) {
    case 'windows':
      return {
        title: 'Windows 图形向导安装（装有 Word，或同时装有 Word + WPS）',
        steps: [
          '保存正在编辑的文档，完全关闭所有 Microsoft Word 与 WPS 文字窗口。',
          `双击下载好的 WordGit-${v}-Setup.exe（若弹出 SmartScreen 提示，点击「更多信息 → 仍要运行」）。`,
          '按需选择历史数据目录（默认 %LOCALAPPDATA%\\WordGit；无 Git 2.46+ 时向导会自动从国内镜像下载精简版 MinGit），勾选同意免责声明后点击「安装 / 更新」。',
          '重新打开 Word 或 WPS 文字，顶部功能区出现 WordGit 选项卡即安装完成。',
        ],
        commandLabel: '可选：PowerShell 校验安装包 SHA-256',
        command: `Get-FileHash .\\WordGit-${v}-Setup.exe -Algorithm SHA256`,
      }
    case 'windows-wps':
      return {
        title: 'Windows 仅使用 WPS 文字（电脑未安装 Microsoft Word）',
        steps: [
          `下载 WordGit-${v}-windows.zip，完整解压到长期保留的目录（如 D:\\Tools\\WordGit）。`,
          '保存文档并关闭 WPS 文字，在解压目录打开 PowerShell 执行下方两条部署命令。',
          '重新打开 WPS 文字，首次弹出信任加载项提示时点击「确定」，顶部即出现 WordGit 选项卡。',
        ],
        commandLabel: '在解压目录运行部署命令（PowerShell）',
        command: `.\\bin\\wordgit.exe git install\n.\\bin\\wordgit.exe install --addin .\\addin-wps`,
      }
    case 'linux':
      return {
        title: 'Linux x86_64 安装（WPS 文字个人版 12.1+）',
        steps: [
          '确认系统已安装 git 与 WPS 文字个人版 12.1+，保存并退出 WPS。',
          `在下载目录打开终端执行下方一键解压与安装命令（安装完成后解压目录可删除）。`,
          '重新启动 WPS 文字，首次载入询问「是否信任 WordGit 加载项」时点击「确定」。',
        ],
        commandLabel: '终端一键解压安装命令',
        command: `tar -xzf WordGit-${v}-linux-x86_64.tar.gz && cd WordGit-${v}-linux-x86_64 && ./install.sh`,
      }
    case 'macos':
      return {
        title: 'macOS 安装（Apple Silicon / Intel 通用，WPS Office ≥ 6.15）',
        steps: [
          '确认已安装 Git（xcode-select --install 或 brew install git），保存并按 ⌘ + Q 完全退出 WPS Office。',
          `解压下载的 WordGit-${v}-macos-universal.tar.gz，双击目录中的 Install.command（自动清除隔离属性并部署到沙盒），或运行下方终端命令。`,
          '重新打开 WPS Office，首次提示信任 WordGit 加载项时点击「确定」。',
        ],
        commandLabel: '终端解压并安装命令',
        command: `tar -xzf WordGit-${v}-macos-universal.tar.gz && cd WordGit-${v}-macos-universal && ./install.sh`,
      }
  }
})

async function copyText(text: string, key: string) {
  try {
    await navigator.clipboard.writeText(text)
    copiedKey.value = key
    setTimeout(() => {
      if (copiedKey.value === key) copiedKey.value = ''
    }, 1800)
  } catch {
    copiedKey.value = ''
  }
}

function detectPlatform() {
  if (typeof navigator === 'undefined') return
  const ua = (navigator.userAgent || '').toLowerCase()
  const platform = ((navigator as unknown as { userAgentData?: { platform?: string } }).userAgentData?.platform || navigator.platform || '').toLowerCase()
  const combined = `${platform} ${ua}`
  if (combined.includes('mac')) {
    detectedOs.value = 'macos'
    activeGuideOs.value = 'macos'
  } else if (combined.includes('linux') && !combined.includes('android')) {
    detectedOs.value = 'linux'
    activeGuideOs.value = 'linux'
  } else {
    detectedOs.value = 'windows'
    activeGuideOs.value = 'windows'
  }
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
      .filter((a): a is Record<string, unknown> => !!a && typeof a === 'object' && typeof (a as Record<string, unknown>).name === 'string')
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

async function loadGitHubReleases() {
  loadingApi.value = true
  const cacheKey = 'wordgit.gh.releases.v1'
  try {
    const cached = sessionStorage.getItem(cacheKey)
    if (cached) {
      const { at, items } = JSON.parse(cached) as { at: number; items: ReleaseEntry[] }
      if (Date.now() - at < 5 * 60 * 1000 && Array.isArray(items) && items.length > 0) {
        applyReleases(items)
        loadingApi.value = false
        return
      }
    }
  } catch {
    // ignore storage errors
  }

  try {
    const response = await fetch(`https://api.github.com/repos/${REPO}/releases?per_page=30`, {
      headers: { Accept: 'application/vnd.github+json' },
    })
    if (!response.ok) {
      apiNote.value = '当前使用默认版本直链；你也可以前往 GitHub Releases 查看全部历史版本。'
      return
    }
    const data: unknown = await response.json()
    const parsed = parseReleases(data)
    if (parsed.length > 0) {
      applyReleases(parsed)
      try {
        sessionStorage.setItem(cacheKey, JSON.stringify({ at: Date.now(), items: parsed }))
      } catch {
        // ignore quota errors
      }
    }
  } catch {
    apiNote.value = '未能实时同步版本列表，已启用 GitHub Release 直链兜底。'
  } finally {
    loadingApi.value = false
  }
}

function applyReleases(list: ReleaseEntry[]) {
  releases.value = list
  const latestStable = list.find((r) => !r.prerelease) ?? list[0]
  if (latestStable) {
    selectedTag.value = latestStable.tag
  }
}

onMounted(() => {
  detectPlatform()
  loadGitHubReleases()
})
</script>

<template>
  <div class="wg-dl-wrap" :class="{ compact: props.compact }">
    <!-- Top Control Bar: OS Recommendation + Version Picker -->
    <div class="wg-dl-hero">
      <div class="wg-dl-rec">
        <div class="wg-dl-eyebrow">
          <span class="wg-dl-dot" />
          <span>已识别当前环境：{{ recommended.osLabel }} · {{ recommended.editorLabel }}</span>
        </div>
        <div class="wg-dl-headline">
          WordGit <span>v{{ ver }}</span>
          <span v-if="currentRelease.prerelease" class="wg-dl-tag beta">Beta 预览版</span>
          <span v-else class="wg-dl-tag">正式版</span>
          <span v-if="currentRelease.publishedAt" class="wg-dl-date">
            发布于 {{ formatDate(currentRelease.publishedAt) }}
          </span>
        </div>
        <p class="wg-dl-sub">
          内置预编译 Rust 静态内核，免管理员权限、免装 VC++ 运行库与 Rust 工具链。
        </p>
      </div>

      <div class="wg-dl-controls">
        <label class="wg-dl-select-wrap">
          <span class="wg-dl-select-label">选择发行版本</span>
          <select v-model="selectedTag" class="wg-dl-select" aria-label="选择 WordGit 版本">
            <optgroup v-if="stableReleases.length" label="正式发布版 (Stable)">
              <option v-for="(rel, idx) in stableReleases" :key="rel.tag" :value="rel.tag">
                {{ rel.tag }}{{ idx === 0 ? '（最新正式版）' : '' }}{{ rel.publishedAt ? ` · ${formatDate(rel.publishedAt)}` : '' }}
              </option>
            </optgroup>
            <optgroup v-if="betaReleases.length" label="测试预览版 (Beta)">
              <option v-for="rel in betaReleases" :key="rel.tag" :value="rel.tag">
                {{ rel.tag }}（Beta）{{ rel.publishedAt ? ` · ${formatDate(rel.publishedAt)}` : '' }}
              </option>
            </optgroup>
          </select>
        </label>

        <div class="wg-dl-primary-row">
          <a
            v-if="recommended.pkg.available"
            class="wg-dl-btn primary"
            :href="recommended.pkg.url"
            target="_blank"
            rel="noopener noreferrer"
          >
            <span>直接下载 {{ recommended.pkg.fileName }}</span>
            <span v-if="recommended.pkg.sizeText" class="wg-dl-size">{{ recommended.pkg.sizeText }}</span>
          </a>
          <a
            v-else
            class="wg-dl-btn secondary"
            :href="currentRelease.htmlUrl"
            target="_blank"
            rel="noopener noreferrer"
          >
            前往 {{ tag }} 发布页查看资产 →
          </a>
          <a
            class="wg-dl-btn secondary"
            :href="currentRelease.htmlUrl"
            target="_blank"
            rel="noopener noreferrer"
          >
            GitHub Release 页面 ↗
          </a>
        </div>
      </div>
    </div>

    <!-- All Platform Direct Download Cards -->
    <div class="wg-dl-grid">
      <!-- Card 1: Windows Setup.exe -->
      <div
        class="wg-dl-card"
        :class="{ active: activeGuideOs === 'windows' }"
        @click="activeGuideOs = 'windows'"
      >
        <div class="wg-dl-card-top">
          <div class="wg-dl-card-head">
            <span class="wg-dl-os">Windows · Word &amp; WPS</span>
            <span class="wg-dl-badge">推荐向导</span>
          </div>
          <p class="wg-dl-desc">
            适用于安装桌面版 Microsoft Word 的 Windows 10/11 电脑；若同时装有 WPS 文字会自动一并部署。
          </p>
        </div>
        <div class="wg-dl-card-foot">
          <code class="wg-dl-file">{{ packages.setup.fileName }}</code>
          <div class="wg-dl-card-actions">
            <span v-if="packages.setup.sizeText" class="wg-dl-meta">{{ packages.setup.sizeText }}</span>
            <a
              v-if="packages.setup.available"
              class="wg-dl-link"
              :href="packages.setup.url"
              target="_blank"
              rel="noopener noreferrer"
              @click.stop
            >
              直接下载 ↓
            </a>
            <span v-else class="wg-dl-unavailable">该版未附带</span>
          </div>
        </div>
      </div>

      <!-- Card 2: Windows ZIP / WPS-only -->
      <div
        class="wg-dl-card"
        :class="{ active: activeGuideOs === 'windows-wps' }"
        @click="activeGuideOs = 'windows-wps'"
      >
        <div class="wg-dl-card-top">
          <div class="wg-dl-card-head">
            <span class="wg-dl-os">Windows · 免安装 ZIP / 仅 WPS</span>
            <span class="wg-dl-badge">离线 / 纯 WPS</span>
          </div>
          <p class="wg-dl-desc">
            内含图形安装器、环境检查脚本与独立二进制；未安装 Word、仅用 WPS 文字的电脑下载此包部署。
          </p>
        </div>
        <div class="wg-dl-card-foot">
          <code class="wg-dl-file">{{ packages.winZip.fileName }}</code>
          <div class="wg-dl-card-actions">
            <span v-if="packages.winZip.sizeText" class="wg-dl-meta">{{ packages.winZip.sizeText }}</span>
            <a
              v-if="packages.winZip.available"
              class="wg-dl-link"
              :href="packages.winZip.url"
              target="_blank"
              rel="noopener noreferrer"
              @click.stop
            >
              直接下载 ↓
            </a>
            <span v-else class="wg-dl-unavailable">该版未附带</span>
          </div>
        </div>
      </div>

      <!-- Card 3: Linux x86_64 -->
      <div
        class="wg-dl-card"
        :class="{ active: activeGuideOs === 'linux' }"
        @click="activeGuideOs = 'linux'"
      >
        <div class="wg-dl-card-top">
          <div class="wg-dl-card-head">
            <span class="wg-dl-os">Linux x86_64 · WPS 文字</span>
            <span class="wg-dl-badge">musl 静态包</span>
          </div>
          <p class="wg-dl-desc">
            零动态库依赖静态内核 + WPS JS 加载项，适用于 Ubuntu / Debian / Arch / Fedora 等主流发行版。
          </p>
        </div>
        <div class="wg-dl-card-foot">
          <code class="wg-dl-file">{{ packages.linux.fileName }}</code>
          <div class="wg-dl-card-actions">
            <span v-if="packages.linux.sizeText" class="wg-dl-meta">{{ packages.linux.sizeText }}</span>
            <a
              v-if="packages.linux.available"
              class="wg-dl-link"
              :href="packages.linux.url"
              target="_blank"
              rel="noopener noreferrer"
              @click.stop
            >
              直接下载 ↓
            </a>
            <span v-else class="wg-dl-unavailable">该版未附带</span>
          </div>
        </div>
      </div>

      <!-- Card 4: macOS Universal -->
      <div
        class="wg-dl-card"
        :class="{ active: activeGuideOs === 'macos' }"
        @click="activeGuideOs = 'macos'"
      >
        <div class="wg-dl-card-top">
          <div class="wg-dl-card-head">
            <span class="wg-dl-os">macOS · WPS Office</span>
            <span class="wg-dl-badge">M 系列 / Intel</span>
          </div>
          <p class="wg-dl-desc">
            Universal 通用二进制，双击 Install.command 自动部署到 WPS 沙盒容器并配置 LaunchAgent 保活。
          </p>
        </div>
        <div class="wg-dl-card-foot">
          <code class="wg-dl-file">{{ packages.macos.fileName }}</code>
          <div class="wg-dl-card-actions">
            <span v-if="packages.macos.sizeText" class="wg-dl-meta">{{ packages.macos.sizeText }}</span>
            <a
              v-if="packages.macos.available"
              class="wg-dl-link"
              :href="packages.macos.url"
              target="_blank"
              rel="noopener noreferrer"
              @click.stop
            >
              直接下载 ↓
            </a>
            <a
              v-else
              class="wg-dl-link muted"
              :href="withBase('/guide/wps-and-macos#安装-macos')"
              @click.stop
            >
              源码构建指南 →
            </a>
          </div>
        </div>
      </div>
    </div>

    <!-- Interactive Quick-Install Steps for Selected Card -->
    <div class="wg-dl-steps">
      <div class="wg-dl-steps-bar">
        <div class="wg-dl-steps-tabs" role="tablist" aria-label="切换安装步骤说明">
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'windows' }"
            @click="activeGuideOs = 'windows'"
          >
            Windows 向导安装
          </button>
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'windows-wps' }"
            @click="activeGuideOs = 'windows-wps'"
          >
            Windows 仅 WPS
          </button>
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'linux' }"
            @click="activeGuideOs = 'linux'"
          >
            Linux WPS
          </button>
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'macos' }"
            @click="activeGuideOs = 'macos'"
          >
            macOS WPS
          </button>
        </div>
        <div class="wg-dl-extra-links">
          <a
            v-if="packages.sums.available"
            :href="packages.sums.url"
            target="_blank"
            rel="noopener noreferrer"
          >
            SHA256SUMS.txt ↗
          </a>
          <a v-if="props.compact" :href="withBase('/guide/installation')">
            完整安装与排障文档 →
          </a>
          <button
            v-else-if="currentRelease.body"
            type="button"
            class="wg-dl-notes-toggle"
            @click="notesOpen = !notesOpen"
          >
            {{ notesOpen ? '收起此版本更新说明 ▴' : `查看 ${tag} 更新说明 ▾` }}
          </button>
        </div>
      </div>

      <div class="wg-dl-steps-body">
        <div class="wg-dl-steps-title">{{ quickSteps.title }}</div>
        <ol class="wg-dl-ol">
          <li v-for="(line, idx) in quickSteps.steps" :key="idx">{{ line }}</li>
        </ol>

        <div class="wg-dl-cmd-box">
          <div class="wg-dl-cmd-head">
            <span>{{ quickSteps.commandLabel }}</span>
            <button
              type="button"
              class="wg-dl-copy"
              @click="copyText(quickSteps.command, 'cmd')"
            >
              {{ copiedKey === 'cmd' ? '已复制 ✓' : '复制命令' }}
            </button>
          </div>
          <pre class="wg-dl-pre"><code>{{ quickSteps.command }}</code></pre>
        </div>
      </div>

      <div v-if="!props.compact && notesOpen && currentRelease.body" class="wg-dl-notes">
        <div class="wg-dl-notes-head">
          <strong>{{ currentRelease.name }} 更新说明</strong>
          <a :href="currentRelease.htmlUrl" target="_blank" rel="noopener noreferrer">在 GitHub 查看 ↗</a>
        </div>
        <pre class="wg-dl-notes-body">{{ currentRelease.body }}</pre>
      </div>

      <div v-if="apiNote" class="wg-dl-footnote">
        {{ apiNote }}
      </div>
    </div>
  </div>
</template>

<style scoped>
.wg-dl-wrap {
  display: flex;
  flex-direction: column;
  gap: 14px;
  margin: 18px 0 24px;
}

.wg-dl-wrap.compact {
  margin: 0;
}

.wg-dl-hero {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-end;
  justify-content: space-between;
  gap: 18px 24px;
  padding: 20px 22px;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
}

.wg-dl-rec {
  flex: 1 1 300px;
  min-width: 0;
}

.wg-dl-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  font-size: 12px;
  color: var(--wg-muted);
  margin-bottom: 6px;
}

.wg-dl-dot {
  width: 7px;
  height: 7px;
  border-radius: 999px;
  background: var(--wg-dot-ok);
  flex-shrink: 0;
}

.wg-dl-headline {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 8px 10px;
  font-size: 21px;
  font-weight: 700;
  letter-spacing: -0.02em;
  color: var(--wg-text);
  line-height: 1.3;
}

.wg-dl-tag {
  font-size: 11.5px;
  font-weight: 500;
  padding: 1px 7px;
  border-radius: 999px;
  border: 1px solid var(--wg-border);
  background: var(--wg-badge-bg);
  color: var(--wg-badge-fg);
  vertical-align: middle;
}

.wg-dl-tag.beta {
  border-color: #d97706;
}

.wg-dl-date {
  font-size: 12.5px;
  font-weight: 400;
  color: var(--wg-muted);
}

.wg-dl-sub {
  margin: 6px 0 0 !important;
  font-size: 13.5px;
  line-height: 1.6 !important;
  color: var(--vp-c-text-2);
}

.wg-dl-controls {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 10px;
  flex: 1 1 320px;
  max-width: 460px;
}

.wg-dl-select-wrap {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.wg-dl-select-label {
  font-size: 11.5px;
  font-weight: 600;
  color: var(--wg-muted);
}

.wg-dl-select {
  width: 100%;
  padding: 7px 11px;
  font-size: 13.5px;
  font-family: var(--vp-font-family-base);
  border-radius: 7px;
  border: 1px solid var(--wg-border-strong);
  background-color: var(--wg-card-subtle);
  color: var(--wg-text);
  cursor: pointer;
  outline: none;
}

.wg-dl-select:focus {
  border-color: var(--wg-text);
}

.wg-dl-primary-row {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.wg-dl-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  padding: 8px 14px;
  font-size: 13.5px;
  font-weight: 600;
  border-radius: 7px;
  text-decoration: none !important;
  transition: background-color 140ms ease, border-color 140ms ease, opacity 140ms ease;
  cursor: pointer;
}

.wg-dl-btn.primary {
  flex: 1 1 auto;
  background: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text) !important;
  border: 1px solid var(--vp-button-brand-border);
}

.wg-dl-btn.primary:hover {
  background: var(--vp-button-brand-hover-bg);
  border-color: var(--vp-button-brand-hover-border);
}

.wg-dl-btn.secondary {
  background: var(--vp-button-alt-bg);
  color: var(--vp-button-alt-text) !important;
  border: 1px solid var(--vp-button-alt-border);
  font-weight: 500;
}

.wg-dl-btn.secondary:hover {
  background: var(--vp-button-alt-hover-bg);
  border-color: var(--vp-button-alt-hover-border);
}

.wg-dl-size {
  font-size: 11.5px;
  font-weight: 400;
  opacity: 0.82;
}

.wg-dl-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}

@media (max-width: 720px) {
  .wg-dl-grid {
    grid-template-columns: 1fr;
  }
}

.wg-dl-card {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  gap: 12px;
  padding: 15px 16px;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  cursor: pointer;
  transition: border-color 140ms ease, background-color 140ms ease;
}

.wg-dl-card:hover {
  border-color: var(--wg-border-strong);
}

.wg-dl-card.active {
  border-color: var(--wg-text);
  background: var(--wg-card-subtle);
}

.wg-dl-card-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-bottom: 6px;
}

.wg-dl-os {
  font-size: 14px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-dl-badge {
  font-size: 11px;
  padding: 1px 6px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-badge-bg);
  color: var(--wg-muted);
  white-space: nowrap;
}

.wg-dl-desc {
  margin: 0 !important;
  font-size: 12.5px;
  line-height: 1.6 !important;
  color: var(--wg-muted);
}

.wg-dl-card-foot {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding-top: 10px;
  border-top: 1px solid var(--wg-border);
}

.wg-dl-file {
  font-family: var(--vp-font-family-mono);
  font-size: 11.5px !important;
  padding: 2px 6px !important;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-badge-bg);
  color: var(--wg-text);
  max-width: 100%;
  overflow-wrap: anywhere;
}

.wg-dl-card-actions {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  margin-left: auto;
}

.wg-dl-meta {
  font-size: 11.5px;
  color: var(--wg-muted);
}

.wg-dl-link {
  font-size: 12.5px;
  font-weight: 600 !important;
  color: var(--wg-text) !important;
  text-decoration: none !important;
  padding: 3px 9px;
  border-radius: 5px;
  border: 1px solid var(--wg-border-strong);
  background: var(--wg-card-bg);
  white-space: nowrap;
  transition: background-color 140ms ease, border-color 140ms ease;
}

.wg-dl-link:hover {
  border-color: var(--wg-text);
  background: var(--vp-c-bg-soft);
}

.wg-dl-link.muted {
  font-weight: 500 !important;
  color: var(--wg-muted) !important;
}

.wg-dl-unavailable {
  font-size: 12px;
  color: var(--wg-muted);
}

.wg-dl-steps {
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
}

.wg-dl-steps-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 14px;
  padding: 10px 14px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
}

.wg-dl-steps-tabs {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}

.wg-dl-tab {
  font-size: 12.5px;
  padding: 4px 10px;
  border-radius: 6px;
  color: var(--wg-muted);
  cursor: pointer;
  transition: background-color 140ms ease, color 140ms ease;
}

.wg-dl-tab:hover {
  color: var(--wg-text);
}

.wg-dl-tab.active {
  background: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text);
  font-weight: 500;
}

.wg-dl-extra-links {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  font-size: 12.5px;
}

.wg-dl-extra-links a,
.wg-dl-notes-toggle {
  color: var(--wg-text) !important;
  font-size: 12.5px;
  font-weight: 500;
  text-decoration: none !important;
  cursor: pointer;
}

.wg-dl-extra-links a:hover,
.wg-dl-notes-toggle:hover {
  text-decoration: underline !important;
}

.wg-dl-steps-body {
  padding: 16px 18px;
}

.wg-dl-steps-title {
  font-size: 14px;
  font-weight: 600;
  color: var(--wg-text);
  margin-bottom: 8px;
}

.wg-dl-ol {
  margin: 0 0 14px !important;
  padding-left: 20px !important;
  font-size: 13.5px;
  color: var(--vp-c-text-2);
}

.wg-dl-ol li {
  line-height: 1.7 !important;
  margin: 3px 0;
}

.wg-dl-cmd-box {
  border: 1px solid var(--wg-border);
  border-radius: 8px;
  background: var(--wg-card-subtle);
  overflow: hidden;
}

.wg-dl-cmd-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 6px 12px;
  border-bottom: 1px solid var(--wg-border);
  font-size: 12px;
  color: var(--wg-muted);
}

.wg-dl-copy {
  font-size: 11.5px;
  padding: 2px 8px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
  cursor: pointer;
}

.wg-dl-copy:hover {
  border-color: var(--wg-border-strong);
}

.wg-dl-pre {
  margin: 0 !important;
  padding: 10px 12px !important;
  overflow-x: auto;
  font-family: var(--vp-font-family-mono);
  font-size: 12.5px;
  line-height: 1.6;
  color: var(--wg-text);
  background: transparent !important;
}

.wg-dl-pre code {
  border: 0 !important;
  padding: 0 !important;
  background: transparent !important;
  font-size: inherit !important;
  white-space: pre;
}

.wg-dl-notes {
  border-top: 1px solid var(--wg-border);
  padding: 14px 18px;
  background: var(--wg-card-subtle);
}

.wg-dl-notes-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 13px;
  margin-bottom: 8px;
}

.wg-dl-notes-body {
  margin: 0 !important;
  white-space: pre-wrap;
  word-break: break-word;
  font-family: var(--vp-font-family-base);
  font-size: 13px;
  line-height: 1.7;
  color: var(--vp-c-text-2);
}

.wg-dl-footnote {
  border-top: 1px solid var(--wg-border);
  padding: 8px 16px;
  font-size: 12px;
  color: var(--wg-muted);
  background: var(--wg-card-subtle);
}
</style>
