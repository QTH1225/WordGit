<script setup lang="ts">
import { ref, computed, onMounted } from 'vue'
import { useLocale } from '../i18n'
import {
  type DetectedOs,
  type ReleaseEntry,
  detectUserOs,
  expectedAssetFileName,
  fallbackRelease,
  fetchGitHubReleases,
  latestStableRelease,
  osDisplayLabel,
  resolveAsset,
} from '../releases'

const { link, pick } = useLocale()

const T = {
  zh: {
    download: '下载与安装',
    quickStart: '5 分钟快速上手',
    scenarios: '实战场景指南',
    detectedDownload: (os: string, file: string, size: string) =>
      `已识别 ${os} · 点击自动下载 ${file}${size ? `（${size}）` : ''}`,
    detectedGuide: (os: string) => `已识别 ${os} · 点击前往下载与安装指南`,
    started: (file: string) => `已开始下载 ${file}`,
    verifyLink: '查看安装步骤与 SHA-256 校验 →',
    otherSystems: '安装说明与其他系统',
    trustAria: '核心特性与开源声明',
    gpl: 'GPL-3.0 开源',
    rust: 'Rust 原生内核',
    local: '历史 100% 存本机',
  },
  en: {
    download: 'Download & Install',
    quickStart: '5-Minute Quick Start',
    scenarios: 'Real-World Scenarios',
    detectedDownload: (os: string, file: string, size: string) =>
      `Detected ${os} · Click to download ${file}${size ? ` (${size})` : ''}`,
    detectedGuide: (os: string) => `Detected ${os} · Click to open the download & install guide`,
    started: (file: string) => `Downloading ${file}`,
    verifyLink: 'Installation steps & SHA-256 check →',
    otherSystems: 'Install guide & other systems',
    trustAria: 'Key features and license',
    gpl: 'GPL-3.0 open source',
    rust: 'Native Rust core',
    local: 'History stays 100% local',
  },
}
const t = computed(() => pick(T))

const os = ref<DetectedOs>('windows')
const releases = ref<ReleaseEntry[]>([fallbackRelease()])
const downloadTriggered = ref(false)

const targetPackage = computed(() => {
  const latest = latestStableRelease(releases.value)
  const fileName = expectedAssetFileName(latest.version, os.value)
  const direct = resolveAsset(latest, fileName)
  if (direct.available) {
    return { release: latest, ...direct }
  }
  // If latest stable doesn't include this platform asset yet, check any release that does.
  for (const rel of releases.value) {
    const candidate = resolveAsset(rel, expectedAssetFileName(rel.version, os.value))
    if (candidate.available) {
      return { release: rel, ...candidate }
    }
  }
  return { release: latest, ...direct }
})

const primaryHref = computed(() =>
  targetPackage.value.available ? targetPackage.value.url : link('/guide/installation')
)

const osHint = computed(() => {
  const pkg = targetPackage.value
  const label = osDisplayLabel(os.value)
  if (pkg.available) {
    return t.value.detectedDownload(label, pkg.fileName, pkg.sizeText)
  }
  return t.value.detectedGuide(label)
})

function onPrimaryClick() {
  if (targetPackage.value.available) {
    downloadTriggered.value = true
  }
}

onMounted(async () => {
  os.value = detectUserOs()
  const res = await fetchGitHubReleases()
  releases.value = res.items
})
</script>

<template>
  <div class="wg-hero-actions-wrap">
    <div class="wg-hero-actions">
      <div class="action">
        <a
          class="VPButton medium brand wg-hero-dl-btn"
          :href="primaryHref"
          :download="targetPackage.available ? targetPackage.fileName : undefined"
          :rel="targetPackage.available ? 'noopener noreferrer' : undefined"
          :title="osHint"
          @click="onPrimaryClick"
        >
          {{ t.download }}
        </a>
      </div>
      <div class="action">
        <a class="VPButton medium alt" :href="link('/guide/quick-start')">
          {{ t.quickStart }}
        </a>
      </div>
      <div class="action">
        <a class="VPButton medium alt" :href="link('/guide/best-practices')">
          {{ t.scenarios }}
        </a>
      </div>
    </div>

    <div class="wg-hero-os-caption">
      <template v-if="downloadTriggered && targetPackage.available">
        <span class="wg-hero-os-started">{{ t.started(targetPackage.fileName) }}</span>
        <span class="wg-hero-os-sep">·</span>
        <a :href="link('/guide/installation')">{{ t.verifyLink }}</a>
      </template>
      <template v-else>
        <span>{{ osHint }}</span>
        <span class="wg-hero-os-sep">·</span>
        <a :href="link('/guide/installation')">{{ t.otherSystems }}</a>
      </template>
    </div>

    <div class="wg-hero-trust" :aria-label="t.trustAria">
      <span class="wg-hero-trust-item">
        <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
          <path d="M8 2.2l4.8 1.9v3.6c0 3-2 5.1-4.8 6.1-2.8-1-4.8-3.1-4.8-6.1V4.1L8 2.2z" />
          <path d="M6.1 8.1l1.3 1.3 2.7-2.8" />
        </svg>
        {{ t.gpl }}
      </span>
      <span class="wg-hero-trust-item">
        <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
          <rect x="2.2" y="2.6" width="11.6" height="10.8" rx="1.8" />
          <path d="M2.2 6h11.6" />
        </svg>
        Word 2016–365 &amp; WPS
      </span>
      <span class="wg-hero-trust-item">
        <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
          <path d="M8.8 2L3.5 9h4.2l-.5 5 5.3-7H8.3l.5-5z" />
        </svg>
        {{ t.rust }}
      </span>
      <span class="wg-hero-trust-item">
        <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
          <rect x="3.5" y="7.2" width="9" height="6.2" rx="1.4" />
          <path d="M5.5 7.2V5.3a2.5 2.5 0 0 1 5 0v1.9" />
        </svg>
        {{ t.local }}
      </span>
    </div>
  </div>
</template>

<style scoped>
.wg-hero-actions-wrap {
  padding-top: 24px;
}

.wg-hero-actions {
  display: flex;
  flex-wrap: wrap;
  margin: -6px;
  justify-content: flex-start;
}

.wg-hero-actions .action {
  flex-shrink: 0;
  padding: 6px;
}

.wg-hero-dl-btn {
  display: inline-block;
  border: 1px solid var(--vp-button-brand-border);
  text-align: center;
  font-weight: 500;
  white-space: nowrap;
  cursor: pointer;
  line-height: 38px;
  font-size: 14px;
  padding: 0 20px;
  color: var(--vp-button-brand-text);
  background-color: var(--vp-button-brand-bg);
  text-decoration: none;
}

.wg-hero-dl-btn:hover {
  border-color: var(--vp-button-brand-hover-border);
  color: var(--vp-button-brand-hover-text);
  background-color: var(--vp-button-brand-hover-bg);
}

.wg-hero-dl-btn:active {
  border-color: var(--vp-button-brand-active-border);
  color: var(--vp-button-brand-active-text);
  background-color: var(--vp-button-brand-active-bg);
}

.wg-hero-actions a.VPButton.alt {
  display: inline-block;
  border: 1px solid var(--vp-button-alt-border);
  text-align: center;
  font-weight: 500;
  white-space: nowrap;
  line-height: 38px;
  font-size: 14px;
  padding: 0 20px;
  color: var(--vp-button-alt-text);
  background-color: var(--vp-button-alt-bg);
  text-decoration: none;
}

.wg-hero-actions a.VPButton.alt:hover {
  border-color: var(--vp-button-alt-hover-border);
  color: var(--vp-button-alt-hover-text);
  background-color: var(--vp-button-alt-hover-bg);
}

.wg-hero-os-caption {
  margin-top: 12px;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 6px;
  font-size: 12.5px;
  line-height: 1.5;
  color: var(--vp-c-text-3);
}

.wg-hero-os-started {
  color: var(--vp-c-text-2);
}

.wg-hero-os-sep {
  opacity: 0.6;
}

.wg-hero-os-caption a {
  color: var(--vp-c-text-2);
  text-decoration: underline;
  text-underline-offset: 3px;
  text-decoration-color: var(--vp-c-text-3);
}

.wg-hero-os-caption a:hover {
  color: var(--vp-c-text-1);
  text-decoration-color: var(--vp-c-text-1);
}

.wg-hero-trust {
  margin-top: 14px;
  padding-top: 12px;
  border-top: 1px solid var(--vp-c-divider);
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 14px;
  font-size: 12px;
  line-height: 1.5;
  color: var(--vp-c-text-3);
}

.wg-hero-trust-item {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  white-space: nowrap;
}

.wg-hero-trust-item svg {
  width: 13px;
  height: 13px;
  opacity: 0.78;
  flex-shrink: 0;
}
</style>
