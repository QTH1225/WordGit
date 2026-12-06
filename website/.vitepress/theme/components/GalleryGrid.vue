<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { withBase } from 'vitepress'
import { useLocale } from '../i18n'

interface Shot {
  id: string
  title: string
  tag: string
  caption: string
  file: string
}

const shotsZh: Shot[] = [
  {
    id: 'word-overview',
    title: '完整 Word 编辑器全景',
    tag: '功能区 · 双侧栏 · 正文同框',
    caption: '顶部 19 按钮 WordGit 功能区、左侧项目目录树、中间带批注修订的论文正文与右侧提交图无缝同框。',
    file: 'word-overview.png',
  },
  {
    id: 'commit-graph',
    title: '提交图与远程同步',
    tag: '分支演进 · 推拉状态',
    caption: '清晰查看分支演进、提交记录与远程领先/落后状态，一键预览或对比当前稿。',
    file: 'commit-graph.png',
  },
  {
    id: 'review-pane',
    title: '批注与修订侧栏',
    tag: '按页导航 · 逐条确认',
    caption: '按正文位置汇总所有批注与修订，按类型筛选，点击直达段落并逐条接受或拒绝。',
    file: 'review-pane.png',
  },
  {
    id: 'workspace-pane',
    title: '项目侧栏与多文档仓库',
    tag: '目录树 · 状态徽标',
    caption: '整套论文或标书目录共用一个历史与远程仓库，树形目录与标签栏直观呈现修改/同步徽标。',
    file: 'workspace-pane.png',
  },
  {
    id: 'commit-dialog',
    title: '提交版本',
    tag: '离线 / AI 自动摘要',
    caption: '填写标题与详细说明，支持一键离线或 AI 生成改动摘要，Ctrl + Enter 快速提交。',
    file: 'commit-dialog.png',
  },
  {
    id: 'review-merge',
    title: '返稿合并',
    tag: '三方基准 · 保留返稿',
    caption: '选定返稿文件与当初送审版本，生成原生修订合并稿，并可保留原始返稿为独立分支。',
    file: 'review-merge-dialog.png',
  },
  {
    id: 'create-branch',
    title: '新建分支',
    tag: '任意节点派生路线',
    caption: '在提交图中指定任意历史节点作为起点创建新分支，隔离不同写作或投稿路线。',
    file: 'create-branch-dialog.png',
  },
  {
    id: 'link-remote',
    title: '关联远程仓库',
    tag: 'GitHub / Gitee / 自建',
    caption: '填写仓库地址与分支，快速连接 GitHub、Gitee 或自建 Gitea / GitLab 进行协作。',
    file: 'link-repository-dialog.png',
  },
  {
    id: 'settings-dialog',
    title: '统一设置中心',
    tag: '外观主题 · 启动侧栏 · 诊断维护',
    caption: '5 页统一设置中心（Word 与 WPS 共用）：实时切换中英文与深浅色主题、独立设置启动默认展开项目侧栏或提交图，集中管理 AI 摘要、缓存清理、更新与诊断。',
    file: 'settings-dialog.png',
  },
]

const shotsEn: Record<string, Pick<Shot, 'title' | 'tag' | 'caption'>> = {
  'word-overview': {
    title: 'The full Word editor',
    tag: 'Ribbon · two side panes · document',
    caption:
      'The 19-button WordGit ribbon, the project folder tree on the left, a thesis with comments and tracked changes in the middle and the commit graph on the right, all in one window.',
  },
  'commit-graph': {
    title: 'Commit graph & remote sync',
    tag: 'Branch history · push / pull status',
    caption:
      'See how branches evolve, every commit and whether you are ahead of or behind the remote; preview a version or compare it with the current draft in one click.',
  },
  'review-pane': {
    title: 'Comments & revisions pane',
    tag: 'Page navigation · item-by-item review',
    caption:
      'All comments and tracked changes listed in document order and filterable by type; click to jump to the paragraph and accept or reject each one.',
  },
  'workspace-pane': {
    title: 'Project sidebar & multi-document repository',
    tag: 'Folder tree · status badges',
    caption:
      'A whole thesis or proposal folder shares one history and one remote; the tree and tab bar show change and sync badges at a glance.',
  },
  'commit-dialog': {
    title: 'Commit',
    tag: 'Offline / AI summaries',
    caption:
      'Enter a title and details, or generate a change summary offline or with AI in one click; press Ctrl + Enter to commit.',
  },
  'review-merge': {
    title: 'Merge Returned Draft',
    tag: 'Three-way base · keep the returned file',
    caption:
      'Pick the returned file and the version you originally sent for review to build a native tracked-changes merge, optionally keeping the returned file as its own branch.',
  },
  'create-branch': {
    title: 'New Branch',
    tag: 'Branch from any commit',
    caption:
      'Start a new branch from any commit in the graph to keep different writing or submission routes apart.',
  },
  'link-remote': {
    title: 'Link Repository',
    tag: 'GitHub / Gitee / self-hosted',
    caption:
      'Enter a repository URL and branch to connect to GitHub, Gitee or a self-hosted Gitea / GitLab for collaboration.',
  },
  'settings-dialog': {
    title: 'Unified Settings Center',
    tag: 'Theme · startup panes · diagnostics',
    caption:
      '5-page settings center shared by Word and WPS: live language & light/dark theme switching, independent startup auto-open options for Project Panel and Commit Graph, plus AI summary, cache cleanup, updates and diagnostics.',
  },
}

const { isEn, pick } = useLocale()

const shots = computed<Shot[]>(() =>
  isEn.value ? shotsZh.map((s) => ({ ...s, ...(shotsEn[s.id] ?? {}) })) : shotsZh
)

const ui = computed(() =>
  pick({
    zh: { navAria: '界面功能列表', zoom: '全屏放大', zoomAria: '点击全屏放大当前截图', closeAria: '关闭大图', close: 'Esc 关闭' },
    en: { navAria: 'Interface screenshots', zoom: 'Full screen', zoomAria: 'Open the current screenshot full screen', closeAria: 'Close image', close: 'Esc to close' },
  })
)

const selectedId = ref(shotsZh[0].id)
const activeShot = computed(() => shots.value.find((s) => s.id === selectedId.value) ?? shots.value[0])
const lightboxOpen = ref(false)

function closeModal() {
  lightboxOpen.value = false
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape' && lightboxOpen.value) {
    closeModal()
  }
}

onMounted(() => window.addEventListener('keydown', onKeydown))
onUnmounted(() => window.removeEventListener('keydown', onKeydown))
</script>

<template>
  <div class="wg-showcase">
    <div class="wg-showcase-nav" role="tablist" :aria-label="ui.navAria">
      <button
        v-for="(shot, idx) in shots"
        :key="shot.id"
        type="button"
        role="tab"
        :aria-selected="shot.id === selectedId"
        class="wg-showcase-item"
        :class="{ active: shot.id === selectedId }"
        @click="selectedId = shot.id"
      >
        <span class="wg-showcase-index">{{ String(idx + 1).padStart(2, '0') }}</span>
        <span class="wg-showcase-copy">
          <span class="wg-showcase-title">{{ shot.title }}</span>
          <span class="wg-showcase-tag">{{ shot.tag }}</span>
        </span>
      </button>
    </div>

    <div class="wg-showcase-stage">
      <div class="wg-stage-bar">
        <span class="wg-stage-label">{{ activeShot.title }}</span>
        <button type="button" class="wg-stage-zoom" @click="lightboxOpen = true">
          {{ ui.zoom }}
        </button>
      </div>
      <button
        type="button"
        class="wg-stage-canvas"
        :aria-label="ui.zoomAria"
        @click="lightboxOpen = true"
      >
        <img
          class="wg-shot-light"
          :src="withBase(`/images/${activeShot.file}`)"
          :alt="activeShot.title"
        />
        <img
          class="wg-shot-dark"
          :src="withBase(`/images/dark/${activeShot.file}`)"
          :alt="activeShot.title"
        />
      </button>
      <div class="wg-stage-foot">
        {{ activeShot.caption }}
      </div>
    </div>
  </div>

  <Teleport to="body">
    <div v-if="lightboxOpen" class="wg-lightbox" role="dialog" aria-modal="true" @click.self="closeModal">
      <div class="wg-lightbox-dialog">
        <div class="wg-lightbox-bar">
          <div>
            <div class="wg-lightbox-title">{{ activeShot.title }}</div>
            <div class="wg-lightbox-caption">{{ activeShot.caption }}</div>
          </div>
          <button type="button" class="wg-lightbox-close" :aria-label="ui.closeAria" @click="closeModal">
            {{ ui.close }}
          </button>
        </div>
        <div class="wg-lightbox-body">
          <img
            class="wg-shot-light"
            :src="withBase(`/images/${activeShot.file}`)"
            :alt="activeShot.title"
          />
          <img
            class="wg-shot-dark"
            :src="withBase(`/images/dark/${activeShot.file}`)"
            :alt="activeShot.title"
          />
        </div>
      </div>
    </div>
  </Teleport>
</template>

<style scoped>
.wg-showcase {
  display: grid;
  grid-template-columns: minmax(230px, 272px) minmax(0, 1fr);
  gap: 16px;
  align-items: stretch;
}

.wg-showcase-nav {
  display: flex;
  flex-direction: column;
  gap: 0;
  min-width: 0;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
}

.wg-showcase-item {
  flex: 1 1 0;
  display: flex;
  align-items: center;
  gap: 11px;
  text-align: left;
  padding: 8px 15px;
  border: 0;
  border-bottom: 1px solid var(--wg-border);
  border-left: 3px solid transparent;
  border-radius: 0;
  background: transparent;
  cursor: pointer;
  transition: background-color 140ms ease, border-color 140ms ease;
}

.wg-showcase-item:last-child {
  border-bottom: 0;
}

.wg-showcase-item:hover {
  background: var(--wg-card-subtle);
}

.wg-showcase-item.active {
  background: var(--wg-card-subtle);
  border-left-color: var(--wg-text);
}

.wg-showcase-index {
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
  color: var(--wg-muted);
  flex-shrink: 0;
  opacity: 0.7;
}

.wg-showcase-item.active .wg-showcase-index {
  color: var(--wg-text);
  opacity: 1;
}

.wg-showcase-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.wg-showcase-title {
  font-size: 14px;
  font-weight: 500;
  color: var(--vp-c-text-2);
  line-height: 1.32;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.wg-showcase-item.active .wg-showcase-title {
  font-weight: 600;
  color: var(--wg-text);
}

.wg-showcase-tag {
  font-size: 11.5px;
  line-height: 1.32;
  color: var(--vp-c-text-3);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.wg-showcase-item.active .wg-showcase-tag {
  color: var(--wg-muted);
}

.wg-showcase-stage {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
  min-width: 0;
  height: 576px;
}

.wg-stage-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  height: 46px;
  flex-shrink: 0;
  padding: 0 14px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
}

.wg-stage-label {
  font-size: 13px;
  font-weight: 600;
  color: var(--wg-text);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.wg-stage-zoom {
  font-size: 12px;
  padding: 3px 9px;
  border-radius: 5px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
  cursor: pointer;
  flex-shrink: 0;
  transition: border-color 140ms ease;
}

.wg-stage-zoom:hover {
  border-color: var(--wg-border-strong);
}

.wg-stage-canvas {
  flex: 1 1 0;
  min-height: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 16px;
  background: var(--wg-card-subtle);
  cursor: zoom-in;
  overflow: hidden;
}

.wg-stage-canvas img {
  max-width: 100%;
  max-height: 100%;
  width: auto;
  height: auto;
  object-fit: contain;
  border: 1px solid var(--wg-border);
  border-radius: 6px;
  box-shadow: 0 10px 28px rgba(0, 0, 0, 0.16);
}

.wg-stage-foot {
  display: flex;
  align-items: center;
  flex-shrink: 0;
  height: 66px;
  padding: 8px 16px;
  border-top: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  font-size: 12.5px;
  line-height: 1.5;
  color: var(--wg-muted);
  overflow: hidden;
}

/* Below 900px: horizontal scrollable pill tabs + immediate large canvas */
@media (max-width: 899px) {
  .wg-showcase {
    grid-template-columns: 1fr;
    gap: 12px;
  }

  .wg-showcase-nav {
    flex-direction: row;
    flex-wrap: nowrap;
    overflow-x: auto;
    -webkit-overflow-scrolling: touch;
    gap: 8px;
    padding-bottom: 4px;
    border: 0;
    border-radius: 0;
    background: transparent;
  }

  .wg-showcase-item {
    flex: 0 0 auto;
    padding: 7px 12px;
    border: 1px solid var(--wg-border);
    border-left-width: 1px;
    border-radius: 999px;
    background: var(--wg-card-bg);
  }

  .wg-showcase-item:last-child {
    border-bottom: 1px solid var(--wg-border);
  }

  .wg-showcase-index,
  .wg-showcase-tag {
    display: none;
  }

  .wg-showcase-item.active {
    background: var(--vp-button-brand-bg);
    border-color: var(--vp-button-brand-bg);
  }

  .wg-showcase-item.active .wg-showcase-title {
    color: var(--vp-button-brand-text);
  }

  .wg-showcase-stage {
    height: 400px;
  }

  .wg-stage-canvas {
    padding: 14px;
  }

  .wg-stage-foot {
    height: 78px;
  }
}

.wg-lightbox {
  position: fixed;
  inset: 0;
  z-index: 200;
  background: rgba(9, 9, 11, 0.76);
  backdrop-filter: blur(3px);
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 20px;
}

@media (max-width: 640px) {
  .wg-lightbox {
    padding: 10px;
  }
}

.wg-lightbox-dialog {
  max-width: 1200px;
  width: 100%;
  max-height: 92vh;
  display: flex;
  flex-direction: column;
  border: 1px solid var(--wg-border-strong);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
}

.wg-lightbox-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px 16px;
  padding: 12px 16px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
}

.wg-lightbox-title {
  font-size: 14px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-lightbox-caption {
  font-size: 12px;
  color: var(--wg-muted);
  margin-top: 2px;
}

.wg-lightbox-close {
  font-size: 12px;
  padding: 5px 10px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
  cursor: pointer;
  flex-shrink: 0;
}

.wg-lightbox-close:hover {
  border-color: var(--wg-border-strong);
}

.wg-lightbox-body {
  padding: 16px;
  overflow: auto;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--wg-card-bg);
}

.wg-lightbox-body img {
  max-width: 100%;
  max-height: 76vh;
  object-fit: contain;
  border: 1px solid var(--wg-border);
  border-radius: 6px;
}
</style>
