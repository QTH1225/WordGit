<script setup lang="ts">
import { withBase } from 'vitepress'
</script>

<template>
  <div class="wg-bento-grid">
    <a class="wg-bento-card" :href="withBase('/guide/commits-and-history')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="6" cy="6" r="2.5" />
          <circle cx="6" cy="18" r="2.5" />
          <circle cx="18" cy="15" r="2.5" />
          <path d="M6 8.5v7M6 10c0 3.5 12 1.8 12 2.5" />
        </svg>
      </div>
      <h3>提交图与任意版本回溯</h3>
      <p>可视化追踪分支演进，随时只读预览、原生对比或安全回滚。</p>
      <span class="wg-bento-link">版本管理指南 →</span>
    </a>

    <a class="wg-bento-card" :href="withBase('/guide/ai-commit-assistant')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3l1.9 4.6L18.5 9.5l-4.6 1.9L12 16l-1.9-4.6L5.5 9.5l4.6-1.9z" />
          <path d="M19 16l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8z" />
        </svg>
      </div>
      <h3>离线与 AI 自动摘要</h3>
      <p>自动归纳章节与图表改动，一键接入 DeepSeek、千问或本地 Ollama。</p>
      <span class="wg-bento-link">AI 摘要配置 →</span>
    </a>

    <a class="wg-bento-card" :href="withBase('/guide/return-merge')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z" />
          <path d="M14 3v5h5M9 13h6M9 17h4" />
        </svg>
      </div>
      <h3>导师返稿三方合并</h3>
      <p>以送审版本为基准生成原生修订稿，侧栏逐条确认并留存原始返稿。</p>
      <span class="wg-bento-link">返稿合并流程 →</span>
    </a>

    <a class="wg-bento-card" :href="withBase('/guide/workspace-and-projects')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <rect x="3" y="4" width="18" height="16" rx="2" />
          <path d="M9 4v16M5.5 9h1.5M5.5 13h1.5" />
        </svg>
      </div>
      <h3>项目侧栏与多文档库</h3>
      <p>整套论文目录共用去重历史与远程仓库，左侧目录树秒切稿件。</p>
      <span class="wg-bento-link">多文档项目 →</span>
    </a>

    <a class="wg-bento-card" :href="withBase('/guide/collaboration')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="12" cy="12" r="9" />
          <path d="M3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18" />
        </svg>
      </div>
      <h3>跨平台与自建 Git 协作</h3>
      <p>支持 GitHub、Gitee 及内网 Gitea / GitLab，Win / Linux / macOS 互通。</p>
      <span class="wg-bento-link">远程协作指南 →</span>
    </a>

    <a class="wg-bento-card" :href="withBase('/reference/storage-and-backup')">
      <div class="wg-bento-icon" aria-hidden="true">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3l7 3v5c0 4.6-3 8.4-7 10-4-1.6-7-5.4-7-10V6z" />
          <path d="M9 12l2 2 4-4" />
        </svg>
      </div>
      <h3>Rust 内核与双重保护</h3>
      <p>内容分块去重省空间，fsync 落盘与原子替换，意外崩溃自动恢复。</p>
      <span class="wg-bento-link">存储与安全机制 →</span>
    </a>
  </div>
</template>
