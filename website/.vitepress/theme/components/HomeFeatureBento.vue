<script setup lang="ts">
import { computed } from 'vue'
import { useLocale } from '../i18n'

const { link, pick } = useLocale()

const T = {
  zh: {
    history: {
      title: '提交图与任意版本回溯',
      desc: '可视化追踪分支演进，随时只读预览、原生对比或安全回滚。',
      more: '版本管理指南 →',
    },
    ai: {
      title: '离线与 AI 自动摘要',
      desc: '自动归纳章节与图表改动，一键接入 DeepSeek、千问或本地 Ollama。',
      more: 'AI 摘要配置 →',
    },
    review: {
      title: '导师返稿三方合并',
      desc: '以送审版本为基准生成原生修订稿，侧栏逐条确认并留存原始返稿。',
      more: '返稿合并流程 →',
    },
    projects: {
      title: '项目侧栏与多文档库',
      desc: '整套论文目录共用去重历史与远程仓库，左侧目录树秒切稿件。',
      more: '多文档项目 →',
    },
    remote: {
      title: '跨平台与自建 Git 协作',
      desc: '支持 GitHub、Gitee 及内网 Gitea / GitLab，Win / Linux / macOS 互通。',
      more: '远程协作指南 →',
    },
    storage: {
      title: 'Rust 内核与双重保护',
      desc: '内容分块去重省空间，fsync 落盘与原子替换，意外崩溃自动恢复。',
      more: '存储与安全机制 →',
    },
  },
  en: {
    history: {
      title: 'Commit graph & any-version rollback',
      desc: 'Follow how branches evolve, then preview read-only, compare natively or roll back safely.',
      more: 'Version control guide →',
    },
    ai: {
      title: 'Offline & AI commit summaries',
      desc: 'Summarize section and figure changes automatically; plug in DeepSeek, Qwen or a local Ollama.',
      more: 'Set up AI summaries →',
    },
    review: {
      title: 'Three-way merge of advisor feedback',
      desc: 'Build a native tracked-changes draft against the version you sent, review it item by item and keep the original returned file.',
      more: 'Feedback merge workflow →',
    },
    projects: {
      title: 'Project sidebar & multi-document library',
      desc: 'A whole thesis folder shares one deduplicated history and remote; jump between drafts from the folder tree.',
      more: 'Multi-document projects →',
    },
    remote: {
      title: 'Cross-platform & self-hosted Git',
      desc: 'Works with GitHub, Gitee and intranet Gitea / GitLab, across Windows, Linux and macOS.',
      more: 'Remote collaboration guide →',
    },
    storage: {
      title: 'Rust core with double safeguards',
      desc: 'Chunk-level deduplication saves space; fsync writes, atomic replacement and automatic crash recovery.',
      more: 'Storage & safety →',
    },
  },
}
const t = computed(() => pick(T))
</script>

<template>
  <div class="wg-bento-grid">
    <a class="wg-bento-card" :href="link('/guide/commits-and-history')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="6" cy="6" r="2.5" />
          <circle cx="6" cy="18" r="2.5" />
          <circle cx="18" cy="15" r="2.5" />
          <path d="M6 8.5v7M6 10c0 3.5 12 1.8 12 2.5" />
        </svg>
      </div>
      <h3>{{ t.history.title }}</h3>
      <p>{{ t.history.desc }}</p>
      <span class="wg-bento-link">{{ t.history.more }}</span>
    </a>

    <a class="wg-bento-card" :href="link('/guide/ai-commit-assistant')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3l1.9 4.6L18.5 9.5l-4.6 1.9L12 16l-1.9-4.6L5.5 9.5l4.6-1.9z" />
          <path d="M19 16l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8z" />
        </svg>
      </div>
      <h3>{{ t.ai.title }}</h3>
      <p>{{ t.ai.desc }}</p>
      <span class="wg-bento-link">{{ t.ai.more }}</span>
    </a>

    <a class="wg-bento-card" :href="link('/guide/return-merge')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z" />
          <path d="M14 3v5h5M9 13h6M9 17h4" />
        </svg>
      </div>
      <h3>{{ t.review.title }}</h3>
      <p>{{ t.review.desc }}</p>
      <span class="wg-bento-link">{{ t.review.more }}</span>
    </a>

    <a class="wg-bento-card" :href="link('/guide/workspace-and-projects')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <rect x="3" y="4" width="18" height="16" rx="2" />
          <path d="M9 4v16M5.5 9h1.5M5.5 13h1.5" />
        </svg>
      </div>
      <h3>{{ t.projects.title }}</h3>
      <p>{{ t.projects.desc }}</p>
      <span class="wg-bento-link">{{ t.projects.more }}</span>
    </a>

    <a class="wg-bento-card" :href="link('/guide/collaboration')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="12" cy="12" r="9" />
          <path d="M3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18" />
        </svg>
      </div>
      <h3>{{ t.remote.title }}</h3>
      <p>{{ t.remote.desc }}</p>
      <span class="wg-bento-link">{{ t.remote.more }}</span>
    </a>

    <a class="wg-bento-card" :href="link('/reference/storage-and-backup')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3l7 3v5c0 4.6-3 8.4-7 10-4-1.6-7-5.4-7-10V6z" />
          <path d="M9 12l2 2 4-4" />
        </svg>
      </div>
      <h3>{{ t.storage.title }}</h3>
      <p>{{ t.storage.desc }}</p>
      <span class="wg-bento-link">{{ t.storage.more }}</span>
    </a>
  </div>
</template>
