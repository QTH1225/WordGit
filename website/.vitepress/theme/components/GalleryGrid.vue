<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { withBase } from 'vitepress'

interface Shot {
  id: string
  title: string
  caption: string
  src: string
}

const shots: Shot[] = [
  {
    id: 'commit-graph',
    title: '提交图与远程同步',
    caption: '清晰查看分支演进、提交记录与远程领先/落后状态，一键预览或对比当前稿。',
    src: '/images/commit-graph.png',
  },
  {
    id: 'review-pane',
    title: '批注与修订侧栏',
    caption: '按正文位置汇总所有批注与修订，按类型筛选，点击直达段落并逐条接受或拒绝。',
    src: '/images/review-pane.png',
  },
  {
    id: 'commit-dialog',
    title: '提交版本',
    caption: '填写标题与详细说明，支持一键离线或 AI 生成改动摘要，Ctrl + Enter 快速提交。',
    src: '/images/commit-dialog.png',
  },
  {
    id: 'review-merge',
    title: '返稿合并',
    caption: '选定返稿文件与当初送审版本，生成原生修订合并稿，并可保留原始返稿为独立分支。',
    src: '/images/review-merge-dialog.png',
  },
  {
    id: 'create-branch',
    title: '新建分支',
    caption: '在提交图中指定任意历史节点作为起点创建新分支，隔离不同写作或投稿路线。',
    src: '/images/create-branch-dialog.png',
  },
  {
    id: 'link-remote',
    title: '关联远程仓库',
    caption: '填写仓库地址与分支，快速连接 GitHub、Gitee 或自建 Gitea / GitLab 进行协作。',
    src: '/images/link-repository-dialog.png',
  },
]

const selectedId = ref(shots[0].id)
const activeShot = computed(() => shots.find((s) => s.id === selectedId.value) ?? shots[0])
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
    <div class="wg-showcase-nav" role="tablist" aria-label="界面功能列表">
      <button
        v-for="shot in shots"
        :key="shot.id"
        type="button"
        role="tab"
        :aria-selected="shot.id === selectedId"
        class="wg-showcase-item"
        :class="{ active: shot.id === selectedId }"
        @click="selectedId = shot.id"
      >
        <div class="wg-showcase-title">{{ shot.title }}</div>
        <div class="wg-showcase-desc">{{ shot.caption }}</div>
      </button>
    </div>

    <div class="wg-showcase-stage">
      <div class="wg-stage-bar">
        <div class="wg-stage-heading">
          <span class="wg-stage-label">{{ activeShot.title }}</span>
          <span class="wg-stage-mobile-caption">{{ activeShot.caption }}</span>
        </div>
        <button type="button" class="wg-stage-zoom" @click="lightboxOpen = true">
          全屏放大
        </button>
      </div>
      <button
        type="button"
        class="wg-stage-canvas"
        aria-label="点击全屏放大当前截图"
        @click="lightboxOpen = true"
      >
        <img :src="withBase(activeShot.src)" :alt="activeShot.title" />
      </button>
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
          <button type="button" class="wg-lightbox-close" aria-label="关闭大图" @click="closeModal">
            Esc 关闭
          </button>
        </div>
        <div class="wg-lightbox-body">
          <img :src="withBase(activeShot.src)" :alt="activeShot.title" />
        </div>
      </div>
    </div>
  </Teleport>
</template>

<style scoped>
.wg-showcase {
  display: grid;
  grid-template-columns: minmax(240px, 330px) minmax(0, 1fr);
  gap: 16px;
  align-items: stretch;
}

.wg-showcase-nav {
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-width: 0;
}

.wg-showcase-item {
  text-align: left;
  padding: 11px 14px;
  border: 1px solid transparent;
  border-left: 2px solid transparent;
  border-radius: 8px;
  background: transparent;
  cursor: pointer;
  transition: background-color 140ms ease, border-color 140ms ease;
}

.wg-showcase-item:hover {
  background: var(--wg-card-subtle);
  border-color: var(--wg-border);
}

.wg-showcase-item.active {
  background: var(--wg-card-subtle);
  border-color: var(--wg-border);
  border-left-color: var(--wg-text);
}

.wg-showcase-title {
  font-size: 13.5px;
  font-weight: 600;
  color: var(--wg-text);
  line-height: 1.4;
}

.wg-showcase-desc {
  font-size: 12px;
  line-height: 1.55;
  color: var(--wg-muted);
  margin-top: 3px;
}

.wg-showcase-stage {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
  min-width: 0;
  min-height: 440px;
}

.wg-stage-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 10px 14px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
}

.wg-stage-heading {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.wg-stage-label {
  font-size: 12.5px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-stage-mobile-caption {
  display: none;
  font-size: 12px;
  line-height: 1.5;
  color: var(--wg-muted);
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
  flex: 1;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 20px;
  background: var(--wg-card-subtle);
  cursor: zoom-in;
  min-height: 380px;
}

.wg-stage-canvas img {
  max-width: 100%;
  max-height: 420px;
  width: auto;
  height: auto;
  object-fit: contain;
  border: 1px solid var(--wg-border);
  border-radius: 6px;
  box-shadow: 0 10px 28px rgba(0, 0, 0, 0.16);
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
  }

  .wg-showcase-item {
    flex: 0 0 auto;
    padding: 7px 12px;
    border: 1px solid var(--wg-border);
    border-left-width: 1px;
    border-radius: 999px;
    background: var(--wg-card-bg);
  }

  .wg-showcase-item.active {
    background: var(--vp-button-brand-bg);
    border-color: var(--vp-button-brand-bg);
  }

  .wg-showcase-item.active .wg-showcase-title {
    color: var(--vp-button-brand-text);
  }

  .wg-showcase-desc {
    display: none;
  }

  .wg-stage-mobile-caption {
    display: block;
  }

  .wg-showcase-stage {
    min-height: 320px;
  }

  .wg-stage-canvas {
    padding: 14px;
    min-height: 260px;
  }

  .wg-stage-canvas img {
    max-height: 340px;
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
  max-width: 960px;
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
