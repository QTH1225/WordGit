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
    title: '让下一份重要文档，从告别副本文件名开始',
    sub: '免费开源 · 免管理员权限 · 支持 Microsoft Word 与 WPS（Windows / Linux / macOS）',
    downloadVersion: (version: string, os: string) => `下载 WordGit ${version}（${os}）`,
    download: '下载与安装 WordGit',
    guide: '使用指南 →',
    otherSystems: '其他系统与历史版本',
    bestPractices: '实战场景最佳实践',
  },
  en: {
    title: 'Make your next important document the last one named "final_v3"',
    sub: 'Free & open source · No admin rights needed · Microsoft Word and WPS (Windows / Linux / macOS)',
    downloadVersion: (version: string, os: string) => `Download WordGit ${version} (${os})`,
    download: 'Download & Install WordGit',
    guide: 'Read the guide →',
    otherSystems: 'Other systems & older releases',
    bestPractices: 'Real-world best practices',
  },
}
const t = computed(() => pick(T))

const os = ref<DetectedOs>('windows')
const releases = ref<ReleaseEntry[]>([fallbackRelease()])

const targetPackage = computed(() => {
  const latest = latestStableRelease(releases.value)
  const fileName = expectedAssetFileName(latest.version, os.value)
  const direct = resolveAsset(latest, fileName)
  if (direct.available) return { release: latest, ...direct }
  for (const rel of releases.value) {
    const candidate = resolveAsset(rel, expectedAssetFileName(rel.version, os.value))
    if (candidate.available) return { release: rel, ...candidate }
  }
  return { release: latest, ...direct }
})

const primaryHref = computed(() =>
  targetPackage.value.available ? targetPackage.value.url : link('/guide/installation')
)

const buttonText = computed(() =>
  targetPackage.value.available
    ? t.value.downloadVersion(targetPackage.value.release.version, osDisplayLabel(os.value))
    : t.value.download
)

onMounted(async () => {
  os.value = detectUserOs()
  const res = await fetchGitHubReleases()
  releases.value = res.items
})
</script>

<template>
  <section class="wg-cta-section">
    <div class="wg-cta-card">
      <div class="wg-cta-copy">
        <h2>{{ t.title }}</h2>
        <p class="wg-cta-sub">
          {{ t.sub }}
        </p>
      </div>
      <div class="wg-cta-right">
        <div class="wg-cta-actions">
          <a
            class="VPButton medium brand wg-cta-btn-primary"
            :href="primaryHref"
            :download="targetPackage.available ? targetPackage.fileName : undefined"
            :rel="targetPackage.available ? 'noopener noreferrer' : undefined"
          >
            {{ buttonText }}
          </a>
          <a class="VPButton medium alt wg-cta-btn-alt" :href="link('/guide/quick-start')">
            {{ t.guide }}
          </a>
        </div>
        <div class="wg-cta-links">
          <a :href="link('/guide/installation')">{{ t.otherSystems }}</a>
          <span>·</span>
          <a :href="link('/guide/best-practices')">{{ t.bestPractices }}</a>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.wg-cta-section {
  max-width: 1152px;
  margin: 48px auto 0;
}

.wg-cta-card {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 20px 32px;
  padding: 26px 32px;
  border: 1px solid var(--wg-border);
  border-radius: 12px;
  background: var(--wg-card-subtle);
}

.wg-cta-copy {
  flex: 1 1 320px;
  min-width: 0;
}

.wg-cta-card h2 {
  margin: 0 !important;
  padding: 0 !important;
  border: 0 !important;
  font-size: clamp(19px, 2.3vw, 22px) !important;
  font-weight: 700 !important;
  letter-spacing: -0.02em;
  color: var(--wg-text);
  line-height: 1.35;
}

.wg-cta-sub {
  margin: 7px 0 0 !important;
  font-size: 13.5px;
  line-height: 1.55;
  color: var(--vp-c-text-2);
}

.wg-cta-right {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: 9px;
  flex-shrink: 0;
}

.wg-cta-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
}

.wg-cta-btn-primary {
  display: inline-block;
  border: 1px solid var(--vp-button-brand-border);
  padding: 0 20px;
  line-height: 38px;
  font-size: 14px;
  font-weight: 600;
  color: var(--vp-button-brand-text) !important;
  background: var(--vp-button-brand-bg);
  text-decoration: none !important;
  white-space: nowrap;
}

.wg-cta-btn-primary:hover {
  border-color: var(--vp-button-brand-hover-border);
  background: var(--vp-button-brand-hover-bg);
}

.wg-cta-btn-alt {
  display: inline-block;
  border: 1px solid var(--vp-button-alt-border);
  padding: 0 18px;
  line-height: 38px;
  font-size: 14px;
  font-weight: 500;
  color: var(--vp-button-alt-text) !important;
  background: var(--vp-button-alt-bg);
  text-decoration: none !important;
  white-space: nowrap;
}

.wg-cta-btn-alt:hover {
  border-color: var(--vp-button-alt-hover-border);
  background: var(--vp-button-alt-hover-bg);
}

.wg-cta-links {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 8px;
  font-size: 12.5px;
  color: var(--vp-c-text-3);
}

.wg-cta-links a {
  color: var(--vp-c-text-2) !important;
  text-decoration: none !important;
}

.wg-cta-links a:hover {
  color: var(--wg-text) !important;
  text-decoration: underline !important;
}

@media (max-width: 767px) {
  .wg-cta-card {
    padding: 22px 20px;
    text-align: left;
  }

  .wg-cta-right {
    align-items: flex-start;
    width: 100%;
  }
}
</style>
