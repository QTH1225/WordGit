<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { useLocale } from '../i18n'
import {
  type DetectedOs,
  type ReleaseEntry,
  type ReleaseNoteKey,
  FALLBACK_VERSION,
  RELEASE_NOTES,
  detectUserOs,
  fallbackRelease,
  fetchGitHubReleases,
  formatDate,
  latestStableRelease,
  resolveAsset,
} from '../releases'

const props = withDefaults(
  defineProps<{
    compact?: boolean
  }>(),
  {
    compact: false,
  }
)

type OsId = 'windows' | 'windows-wps' | 'linux' | 'macos'

const { locale, link, pick } = useLocale()

const T = {
  zh: {
    detected: '已识别当前环境：',
    beta: 'Beta 预览版',
    stable: '正式版',
    publishedOn: '发布于',
    sub: '内置预编译 Rust 静态内核，免管理员权限、免装 VC++ 运行库与 Rust 工具链。',
    selectLabel: '选择发行版本',
    selectAria: '选择 WordGit 版本',
    stableGroup: '正式发布版 (Stable)',
    latestStable: '（最新正式版）',
    betaSuffix: '（Beta）',
    betaGroup: '测试预览版 (Beta)',
    directDownload: '直接下载',
    goToRelease: (tag: string) => `前往 ${tag} 发布页查看资产 →`,
    releasePage: 'GitHub Release 页面 ↗',
    cardWinBadge: '推荐向导',
    cardWinDesc: '适用于安装桌面版 Microsoft Word 的 Windows 10/11 电脑；若同时装有 WPS 文字会自动一并部署。',
    cardZipOs: 'Windows · 免安装 ZIP / 仅 WPS',
    cardZipBadge: '离线 / 纯 WPS',
    cardZipDesc: '内含图形安装器、环境检查脚本与独立二进制；未安装 Word、仅用 WPS 文字的电脑下载此包部署。',
    cardLinuxOs: 'Linux x86_64 · WPS 文字',
    cardLinuxBadge: 'musl 静态包',
    cardLinuxDesc: '零动态库依赖静态内核 + WPS JS 加载项，适用于 Ubuntu / Debian / Arch / Fedora 等主流发行版。',
    cardMacBadge: 'M 系列 / Intel',
    cardMacDesc: 'Universal 通用二进制，双击 Install.command 自动部署到 WPS 沙盒容器并配置 LaunchAgent 保活。',
    download: '直接下载 ↓',
    unavailable: '该版未附带',
    buildFromSource: '源码构建指南 →',
    macGuideHash: '#安装-macos',
    stepsAria: '切换安装步骤说明',
    tabWin: 'Windows 向导安装',
    tabWinWps: 'Windows 仅 WPS',
    fullDocs: '完整安装与排障文档 →',
    hideNotes: '收起此版本更新说明 ▴',
    showNotes: (tag: string) => `查看 ${tag} 更新说明 ▾`,
    copied: '已复制 ✓',
    copy: '复制命令',
    notesTitle: (name: string) => `${name} 更新说明`,
    viewOnGitHub: '在 GitHub 查看 ↗',
    macOsLabel: 'macOS（Apple Silicon / Intel）',
    linuxEditor: 'WPS 文字个人版 12.1+',
    winEditor: 'Microsoft Word & WPS 文字',
  },
  en: {
    detected: 'Detected environment: ',
    beta: 'Beta preview',
    stable: 'Stable',
    publishedOn: 'Released',
    sub: 'Ships a prebuilt static Rust core: no admin rights, no VC++ runtime and no Rust toolchain required.',
    selectLabel: 'Release',
    selectAria: 'Choose a WordGit version',
    stableGroup: 'Stable releases',
    latestStable: ' (latest stable)',
    betaSuffix: ' (Beta)',
    betaGroup: 'Beta previews',
    directDownload: 'Download',
    goToRelease: (tag: string) => `See the assets on the ${tag} release page →`,
    releasePage: 'GitHub Release page ↗',
    cardWinBadge: 'Recommended installer',
    cardWinDesc: 'For Windows 10/11 PCs with desktop Microsoft Word; if WPS Writer is also installed, it is set up too.',
    cardZipOs: 'Windows · Portable ZIP / WPS only',
    cardZipBadge: 'Offline / WPS only',
    cardZipDesc: 'Includes the graphical installer, environment-check script and standalone binaries; use it on PCs that have only WPS Writer and no Word.',
    cardLinuxOs: 'Linux x86_64 · WPS Writer',
    cardLinuxBadge: 'Static musl build',
    cardLinuxDesc: 'Static core with no dynamic-library dependencies plus the WPS JS add-in, for Ubuntu, Debian, Arch, Fedora and other mainstream distributions.',
    cardMacBadge: 'Apple Silicon / Intel',
    cardMacDesc: 'Universal binary; double-click Install.command to deploy into the WPS sandbox container and set up a LaunchAgent to keep it running.',
    download: 'Download ↓',
    unavailable: 'Not in this release',
    buildFromSource: 'Build from source →',
    macGuideHash: '#install-macos',
    stepsAria: 'Choose installation instructions',
    tabWin: 'Windows installer',
    tabWinWps: 'Windows WPS only',
    fullDocs: 'Full installation & troubleshooting guide →',
    hideNotes: 'Hide release notes ▴',
    showNotes: (tag: string) => `Show ${tag} release notes ▾`,
    copied: 'Copied ✓',
    copy: 'Copy command',
    notesTitle: (name: string) => `${name} release notes`,
    viewOnGitHub: 'View on GitHub ↗',
    macOsLabel: 'macOS (Apple Silicon / Intel)',
    linuxEditor: 'WPS Writer Personal Edition 12.1+',
    winEditor: 'Microsoft Word & WPS Writer',
  },
}
const t = computed(() => pick(T))

const releases = ref<ReleaseEntry[]>([fallbackRelease()])
const selectedTag = ref(`v${FALLBACK_VERSION}`)
const detectedOs = ref<DetectedOs>('windows')
const activeGuideOs = ref<OsId>('windows')
const apiNote = ref<ReleaseNoteKey>('')
const apiNoteText = computed(() => (apiNote.value ? RELEASE_NOTES[locale.value][apiNote.value] : ''))
const notesOpen = ref(false)
const copiedKey = ref('')

const stableReleases = computed(() => releases.value.filter((r) => !r.prerelease))
const betaReleases = computed(() => releases.value.filter((r) => r.prerelease))

const currentRelease = computed<ReleaseEntry>(() => {
  return releases.value.find((r) => r.tag === selectedTag.value) ?? releases.value[0] ?? fallbackRelease()
})

const ver = computed(() => currentRelease.value.version)
const tag = computed(() => currentRelease.value.tag)

function assetInfo(fileName: string) {
  return resolveAsset(currentRelease.value, fileName)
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
      osLabel: t.value.macOsLabel,
      editorLabel: 'WPS Office for Mac',
      pkg: p.macos,
    }
  }
  if (detectedOs.value === 'linux') {
    return {
      osLabel: 'Linux x86_64',
      editorLabel: t.value.linuxEditor,
      pkg: p.linux,
    }
  }
  return {
    osLabel: 'Windows 10 / 11 x64',
    editorLabel: t.value.winEditor,
    pkg: p.setup,
  }
})

const quickSteps = computed(() => {
  const v = ver.value
  const en = locale.value === 'en'
  switch (activeGuideOs.value) {
    case 'windows':
      return en
        ? {
            title: 'Windows graphical installer (Word installed, or both Word and WPS)',
            steps: [
              'Save your work and fully close every Microsoft Word and WPS Writer window.',
              `Double-click the downloaded WordGit-${v}-Setup.exe (if SmartScreen appears, click "More info → Run anyway").`,
              'Choose the history data folder if needed (default %LOCALAPPDATA%\\WordGit; without Git 2.46+ the wizard downloads a lightweight MinGit from a mirror in China), accept the disclaimer and click "Install / Update" (安装 / 更新).',
              'Reopen Word or WPS Writer; once the WordGit tab appears on the ribbon, installation is complete.',
            ],
            commandLabel: 'Optional: verify the installer SHA-256 in PowerShell',
            command: `Get-FileHash .\\WordGit-${v}-Setup.exe -Algorithm SHA256`,
          }
        : {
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
      return en
        ? {
            title: 'Windows with WPS Writer only (Microsoft Word not installed)',
            steps: [
              `Download WordGit-${v}-windows.zip and extract it completely to a folder you will keep (e.g. D:\\Tools\\WordGit).`,
              'Save your documents and close WPS Writer, then open PowerShell in the extracted folder and run the two deployment commands below.',
              'Reopen WPS Writer; when asked whether to trust the add-in the first time, click "OK" and the WordGit tab appears.',
            ],
            commandLabel: 'Run the deployment commands in the extracted folder (PowerShell)',
            command: `.\\bin\\wordgit.exe git install\n.\\bin\\wordgit.exe install --addin .\\addin-wps`,
          }
        : {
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
      return en
        ? {
            title: 'Linux x86_64 (WPS Writer Personal Edition 12.1+)',
            steps: [
              'Make sure git and WPS Writer Personal Edition 12.1+ are installed, then save your work and quit WPS.',
              'Open a terminal in the download folder and run the extract-and-install command below (the extracted folder can be deleted afterwards).',
              'Restart WPS Writer; when it first asks whether to trust the WordGit add-in, click "OK".',
            ],
            commandLabel: 'One-line extract & install (terminal)',
            command: `tar -xzf WordGit-${v}-linux-x86_64.tar.gz && cd WordGit-${v}-linux-x86_64 && ./install.sh`,
          }
        : {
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
      return en
        ? {
            title: 'macOS (universal: Apple Silicon / Intel, WPS Office ≥ 6.15)',
            steps: [
              'Make sure Git is installed (xcode-select --install or brew install git), save your work and press ⌘ + Q to fully quit WPS Office.',
              `Extract the downloaded WordGit-${v}-macos-universal.tar.gz and double-click Install.command in the folder (it clears the quarantine flag and deploys into the sandbox), or run the terminal command below.`,
              'Reopen WPS Office; when first asked to trust the WordGit add-in, click "OK".',
            ],
            commandLabel: 'Extract & install (terminal)',
            command: `tar -xzf WordGit-${v}-macos-universal.tar.gz && cd WordGit-${v}-macos-universal && ./install.sh`,
          }
        : {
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

onMounted(async () => {
  const os = detectUserOs()
  detectedOs.value = os
  activeGuideOs.value = os
  const result = await fetchGitHubReleases()
  releases.value = result.items
  apiNote.value = result.note
  selectedTag.value = latestStableRelease(result.items).tag
})
</script>

<template>
  <div class="wg-dl-wrap" :class="{ compact: props.compact }">
    <!-- Top Control Bar: OS Recommendation + Version Picker -->
    <div class="wg-dl-hero">
      <div class="wg-dl-rec">
        <div class="wg-dl-eyebrow">
          <span class="wg-dl-dot" />
          <span>{{ t.detected }}{{ recommended.osLabel }} · {{ recommended.editorLabel }}</span>
        </div>
        <div class="wg-dl-headline">
          WordGit <span>v{{ ver }}</span>
          <span v-if="currentRelease.prerelease" class="wg-dl-tag beta">{{ t.beta }}</span>
          <span v-else class="wg-dl-tag">{{ t.stable }}</span>
          <span v-if="currentRelease.publishedAt" class="wg-dl-date">
            {{ t.publishedOn }} {{ formatDate(currentRelease.publishedAt) }}
          </span>
        </div>
        <p class="wg-dl-sub">
          {{ t.sub }}
        </p>
      </div>

      <div class="wg-dl-controls">
        <label class="wg-dl-select-wrap">
          <span class="wg-dl-select-label">{{ t.selectLabel }}</span>
          <select v-model="selectedTag" class="wg-dl-select" :aria-label="t.selectAria">
            <optgroup v-if="stableReleases.length" :label="t.stableGroup">
              <option v-for="(rel, idx) in stableReleases" :key="rel.tag" :value="rel.tag">
                {{ rel.tag }}{{ idx === 0 ? t.latestStable : '' }}{{ rel.publishedAt ? ` · ${formatDate(rel.publishedAt)}` : '' }}
              </option>
            </optgroup>
            <optgroup v-if="betaReleases.length" :label="t.betaGroup">
              <option v-for="rel in betaReleases" :key="rel.tag" :value="rel.tag">
                {{ rel.tag }}{{ t.betaSuffix }}{{ rel.publishedAt ? ` · ${formatDate(rel.publishedAt)}` : '' }}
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
            <span>{{ t.directDownload }} {{ recommended.pkg.fileName }}</span>
            <span v-if="recommended.pkg.sizeText" class="wg-dl-size">{{ recommended.pkg.sizeText }}</span>
          </a>
          <a
            v-else
            class="wg-dl-btn secondary"
            :href="currentRelease.htmlUrl"
            target="_blank"
            rel="noopener noreferrer"
          >
            {{ t.goToRelease(tag) }}
          </a>
          <a
            class="wg-dl-btn secondary"
            :href="currentRelease.htmlUrl"
            target="_blank"
            rel="noopener noreferrer"
          >
            {{ t.releasePage }}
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
            <span class="wg-dl-badge">{{ t.cardWinBadge }}</span>
          </div>
          <p class="wg-dl-desc">
            {{ t.cardWinDesc }}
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
              {{ t.download }}
            </a>
            <span v-else class="wg-dl-unavailable">{{ t.unavailable }}</span>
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
            <span class="wg-dl-os">{{ t.cardZipOs }}</span>
            <span class="wg-dl-badge">{{ t.cardZipBadge }}</span>
          </div>
          <p class="wg-dl-desc">
            {{ t.cardZipDesc }}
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
              {{ t.download }}
            </a>
            <span v-else class="wg-dl-unavailable">{{ t.unavailable }}</span>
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
            <span class="wg-dl-os">{{ t.cardLinuxOs }}</span>
            <span class="wg-dl-badge">{{ t.cardLinuxBadge }}</span>
          </div>
          <p class="wg-dl-desc">
            {{ t.cardLinuxDesc }}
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
              {{ t.download }}
            </a>
            <span v-else class="wg-dl-unavailable">{{ t.unavailable }}</span>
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
            <span class="wg-dl-badge">{{ t.cardMacBadge }}</span>
          </div>
          <p class="wg-dl-desc">
            {{ t.cardMacDesc }}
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
              {{ t.download }}
            </a>
            <a
              v-else
              class="wg-dl-link muted"
              :href="link('/guide/wps-and-macos') + t.macGuideHash"
              @click.stop
            >
              {{ t.buildFromSource }}
            </a>
          </div>
        </div>
      </div>
    </div>

    <!-- Interactive Quick-Install Steps for Selected Card -->
    <div class="wg-dl-steps">
      <div class="wg-dl-steps-bar">
        <div class="wg-dl-steps-tabs" role="tablist" :aria-label="t.stepsAria">
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'windows' }"
            @click="activeGuideOs = 'windows'"
          >
            {{ t.tabWin }}
          </button>
          <button
            type="button"
            class="wg-dl-tab"
            :class="{ active: activeGuideOs === 'windows-wps' }"
            @click="activeGuideOs = 'windows-wps'"
          >
            {{ t.tabWinWps }}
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
          <a v-if="props.compact" :href="link('/guide/installation')">
            {{ t.fullDocs }}
          </a>
          <button
            v-else-if="currentRelease.body"
            type="button"
            class="wg-dl-notes-toggle"
            @click="notesOpen = !notesOpen"
          >
            {{ notesOpen ? t.hideNotes : t.showNotes(tag) }}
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
              {{ copiedKey === 'cmd' ? t.copied : t.copy }}
            </button>
          </div>
          <pre class="wg-dl-pre"><code>{{ quickSteps.command }}</code></pre>
        </div>
      </div>

      <div v-if="!props.compact && notesOpen && currentRelease.body" class="wg-dl-notes">
        <div class="wg-dl-notes-head">
          <strong>{{ t.notesTitle(currentRelease.name) }}</strong>
          <a :href="currentRelease.htmlUrl" target="_blank" rel="noopener noreferrer">{{ t.viewOnGitHub }}</a>
        </div>
        <pre class="wg-dl-notes-body">{{ currentRelease.body }}</pre>
      </div>

      <div v-if="apiNoteText" class="wg-dl-footnote">
        {{ apiNoteText }}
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
