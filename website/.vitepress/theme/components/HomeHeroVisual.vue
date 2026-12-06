<script setup lang="ts">
import { ref, computed } from 'vue'
import { useLocale } from '../i18n'

type TabId = 'graph' | 'ai' | 'merge' | 'workspace'
const activeTab = ref<TabId>('graph')
const selectedHash = ref('08d0383')

const { pick } = useLocale()

const T = {
  zh: {
    panelAria: 'WordGit 核心功能交互示意',
    doc: '毕业论文.docx',
    tabs: { graph: '提交图', ai: 'AI 摘要', merge: '返稿合并', workspace: '项目侧栏' } as Record<TabId, string>,
    commits: [
      {
        hash: '08d0383',
        branch: 'main',
        title: '合并导师一审返稿并更新实验图',
        meta: '今天 14:20 · 2 个父提交',
        detail: '已合入 review/mentor 的 9 条修订，更新图 3 与表 2 数据标注。',
        kind: 'merge',
      },
      {
        hash: '6cc1b79',
        branch: '',
        title: '补充第 3 章边界条件与公式推导',
        meta: '昨天 21:05 · +14 段 / ~3 表',
        detail: '第 3.2 节新增收敛边界推导，第 4.1 节修正对照组采样频率。',
        kind: 'normal',
      },
      {
        hash: '35c3618',
        branch: 'review/mentor',
        title: '文档初始化',
        meta: '3 天前 · 6 章 / 48 段',
        detail: '首次提交自动汇总：包含摘要、研究背景、方法推导与实验结论。',
        kind: 'root',
      },
    ],
    graphHint: '点击任意提交查看变更摘要',
    synced: '已同步 origin/main',
    summaryLabel: '变更摘要',
    aiHead: '自动摘要 · 语义差异分析',
    aiBadge: '离线可用 / 支持大模型',
    aiTitleLabel: '提交标题',
    aiTitle: '补充第 3 章边界条件并修正图 2 标注',
    aiBodyLabel: '详细内容',
    aiBullets: [
      '第 3.2 节：新增初值收敛边界推导（+4 段，+2 公式）',
      '第 4.1 节：更新实验对照组表格数据与单位标注',
      '摘要：精简结论表述，统一术语缩写',
    ],
    aiProviders: '支持 DeepSeek / 通义千问 / 智谱 GLM / OpenAI / 本地 Ollama',
    mergeHead: '批注与修订 · 基准 6cc1b79',
    mergeBadge: '保留原始返稿分支',
    mergeItems: [
      { type: '批注', author: '张老师', page: '第 4 页', text: '此处公式 (3.2) 的符号建议与表 2 保持一致' },
      { type: '插入', author: '张老师', page: '第 6 页', text: '补充了收敛阶误差分析与对照组采样频率说明' },
      { type: '删除', author: '张老师', page: '第 9 页', text: '精简重复背景叙述，直接衔接实验结果' },
    ],
    mergeFoot: '原生嵌入侧栏：点击跳转正文、逐条接受或拒绝、确认后写回原稿',
    wsHead: 'WordGit 项目 · 毕业设计',
    wsBadge: '共用去重历史与远程仓库',
    workspaceFiles: [
      { name: '论文正文.docx', badge: '● ↑1', state: '有未提交修改 · 领先远程 1 版', active: true },
      { name: '开题报告.docx', badge: '已同步', state: '与最新提交一致 · origin/main', active: false },
      { name: '附录/实验原始表.docx', badge: '↓2', state: '协作者已更新 2 个提交，可拉取', active: false },
    ],
    wsFoot: '左侧目录树秒切多份稿件，各稿件独立分支，一键获取或推送整套项目',
  },
  en: {
    panelAria: 'Interactive preview of WordGit core features',
    doc: 'thesis.docx',
    tabs: { graph: 'Commit graph', ai: 'AI summary', merge: 'Feedback merge', workspace: 'Projects' } as Record<TabId, string>,
    commits: [
      {
        hash: '08d0383',
        branch: 'main',
        title: 'Merge advisor’s first-round feedback, update figures',
        meta: 'Today 14:20 · 2 parents',
        detail: 'Merged 9 tracked changes from review/mentor; updated data labels in Figure 3 and Table 2.',
        kind: 'merge',
      },
      {
        hash: '6cc1b79',
        branch: '',
        title: 'Add Chapter 3 boundary conditions and derivations',
        meta: 'Yesterday 21:05 · +14 paragraphs / ~3 tables',
        detail: 'Section 3.2 adds the convergence boundary derivation; Section 4.1 fixes the control-group sampling rate.',
        kind: 'normal',
      },
      {
        hash: '35c3618',
        branch: 'review/mentor',
        title: 'Initial version',
        meta: '3 days ago · 6 chapters / 48 paragraphs',
        detail: 'First-commit summary: abstract, background, method derivation and experimental conclusions.',
        kind: 'root',
      },
    ],
    graphHint: 'Click any commit to see its change summary',
    synced: 'Synced with origin/main',
    summaryLabel: 'Summary',
    aiHead: 'Auto summary · semantic diff',
    aiBadge: 'Works offline / LLM optional',
    aiTitleLabel: 'Commit title',
    aiTitle: 'Add Chapter 3 boundary conditions, fix Figure 2 labels',
    aiBodyLabel: 'Details',
    aiBullets: [
      'Section 3.2: new initial-value convergence boundary derivation (+4 paragraphs, +2 equations)',
      'Section 4.1: updated control-group table data and unit labels',
      'Abstract: tightened conclusions, unified abbreviations',
    ],
    aiProviders: 'Works with DeepSeek / Qwen / Zhipu GLM / OpenAI / local Ollama',
    mergeHead: 'Comments & revisions · base 6cc1b79',
    mergeBadge: 'Returned draft kept as a branch',
    mergeItems: [
      { type: 'Comment', author: 'Prof. Zhang', page: 'Page 4', text: 'Keep the notation in Eq. (3.2) consistent with Table 2' },
      { type: 'Insertion', author: 'Prof. Zhang', page: 'Page 6', text: 'Added convergence-order error analysis and a note on control-group sampling' },
      { type: 'Deletion', author: 'Prof. Zhang', page: 'Page 9', text: 'Trimmed repeated background so it leads straight into the results' },
    ],
    mergeFoot: 'Built into the side pane: jump to the text, accept or reject one by one, then write back to the document',
    wsHead: 'WordGit project · Graduation thesis',
    wsBadge: 'Shared deduplicated history & remote',
    workspaceFiles: [
      { name: 'thesis-main.docx', badge: '● ↑1', state: 'Uncommitted changes · 1 ahead of remote', active: true },
      { name: 'proposal.docx', badge: 'Synced', state: 'Matches latest commit · origin/main', active: false },
      { name: 'appendix/raw-data.docx', badge: '↓2', state: 'A collaborator pushed 2 commits, ready to pull', active: false },
    ],
    wsFoot: 'Switch drafts from the folder tree; each document has its own branches; fetch or push the whole project at once',
  },
}
const t = computed(() => pick(T))

const tabIds: TabId[] = ['graph', 'ai', 'merge', 'workspace']
const tabs = computed(() => tabIds.map((id) => ({ id, label: t.value.tabs[id] })))
const commits = computed(() => t.value.commits)

const selectedCommit = computed(
  () => commits.value.find((c) => c.hash === selectedHash.value) ?? commits.value[0]
)

const mergeItems = computed(() => t.value.mergeItems)
const workspaceFiles = computed(() => t.value.workspaceFiles)
</script>

<template>
  <div class="wg-hero-panel" :aria-label="t.panelAria">
    <div class="wg-hero-bar">
      <div class="wg-hero-title">
        <span class="wg-hero-dot" />
        <span class="wg-hero-doc">{{ t.doc }}</span>
        <span class="wg-hero-pill">main</span>
      </div>
      <div class="wg-hero-tabs" role="tablist">
        <button
          v-for="tab in tabs"
          :key="tab.id"
          type="button"
          role="tab"
          :aria-selected="activeTab === tab.id"
          class="wg-hero-tab"
          :class="{ active: activeTab === tab.id }"
          @click="activeTab = tab.id"
        >
          {{ tab.label }}
        </button>
      </div>
    </div>

    <div class="wg-hero-stage">
      <div
        class="wg-hero-body"
        :class="{ active: activeTab === 'graph' }"
        :aria-hidden="activeTab !== 'graph'"
      >
        <div class="wg-hero-subbar">
          <span>{{ t.graphHint }}</span>
          <span class="wg-hero-sync">{{ t.synced }}</span>
        </div>
        <div class="wg-commit-list">
          <button
            v-for="item in commits"
            :key="item.hash"
            type="button"
            :tabindex="activeTab === 'graph' ? 0 : -1"
            class="wg-commit-row"
            :class="{ selected: item.hash === selectedHash }"
            @click="selectedHash = item.hash"
          >
            <div class="wg-commit-left">
              <span class="wg-node" :class="item.kind" />
              <div class="wg-commit-text">
                <div class="wg-commit-title">
                  <span>{{ item.title }}</span>
                  <span v-if="item.branch" class="wg-ref-tag">{{ item.branch }}</span>
                </div>
                <div class="wg-commit-meta">{{ item.meta }}</div>
              </div>
            </div>
            <code class="wg-hash">{{ item.hash }}</code>
          </button>
        </div>
        <div class="wg-hero-detail wg-hero-detail-fixed">
          <span class="wg-detail-label">{{ t.summaryLabel }}</span>
          <span>{{ selectedCommit.detail }}</span>
        </div>
      </div>

      <div
        class="wg-hero-body"
        :class="{ active: activeTab === 'ai' }"
        :aria-hidden="activeTab !== 'ai'"
      >
        <div class="wg-hero-subbar">
          <span>{{ t.aiHead }}</span>
          <span class="wg-hero-sync">{{ t.aiBadge }}</span>
        </div>
        <div class="wg-ai-box">
          <div class="wg-ai-label">{{ t.aiTitleLabel }}</div>
          <div class="wg-ai-input">{{ t.aiTitle }}</div>
          <div class="wg-ai-label">{{ t.aiBodyLabel }}</div>
          <ul class="wg-ai-bullets">
            <li v-for="line in t.aiBullets" :key="line">{{ line }}</li>
          </ul>
        </div>
        <div class="wg-hero-detail">
          <span>{{ t.aiProviders }}</span>
        </div>
      </div>

      <div
        class="wg-hero-body"
        :class="{ active: activeTab === 'merge' }"
        :aria-hidden="activeTab !== 'merge'"
      >
        <div class="wg-hero-subbar">
          <span>{{ t.mergeHead }}</span>
          <span class="wg-hero-sync">{{ t.mergeBadge }}</span>
        </div>
        <div class="wg-merge-list">
          <div v-for="entry in mergeItems" :key="entry.page + entry.type" class="wg-merge-row">
            <div class="wg-merge-head">
              <span class="wg-ref-tag">{{ entry.type }}</span>
              <span class="wg-merge-who">{{ entry.author }} · {{ entry.page }}</span>
            </div>
            <div class="wg-merge-desc">{{ entry.text }}</div>
          </div>
        </div>
        <div class="wg-hero-detail">
          <span>{{ t.mergeFoot }}</span>
        </div>
      </div>

      <div
        class="wg-hero-body"
        :class="{ active: activeTab === 'workspace' }"
        :aria-hidden="activeTab !== 'workspace'"
      >
        <div class="wg-hero-subbar">
          <span>{{ t.wsHead }}</span>
          <span class="wg-hero-sync">{{ t.wsBadge }}</span>
        </div>
        <div class="wg-merge-list">
          <div
            v-for="file in workspaceFiles"
            :key="file.name"
            class="wg-commit-row"
            :class="{ selected: file.active }"
          >
            <div class="wg-commit-left">
              <span class="wg-node" :class="file.active ? 'merge' : 'normal'" />
              <div class="wg-commit-text">
                <div class="wg-commit-title">
                  <span>{{ file.name }}</span>
                </div>
                <div class="wg-commit-meta">{{ file.state }}</div>
              </div>
            </div>
            <span class="wg-ref-tag">{{ file.badge }}</span>
          </div>
        </div>
        <div class="wg-hero-detail">
          <span>{{ t.wsFoot }}</span>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.wg-hero-panel {
  width: 100%;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
  text-align: left;
}

.wg-hero-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 10px 14px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
}

.wg-hero-title {
  display: flex;
  align-items: center;
  gap: 7px;
  min-width: 0;
}

.wg-hero-dot {
  width: 8px;
  height: 8px;
  border-radius: 999px;
  background: var(--wg-dot-active);
  flex-shrink: 0;
}

.wg-hero-doc {
  font-size: 13px;
  font-weight: 600;
  color: var(--wg-text);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.wg-hero-pill {
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
  padding: 1px 6px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-badge-bg);
  color: var(--wg-badge-fg);
}

.wg-hero-tabs {
  display: inline-flex;
  gap: 2px;
  padding: 2px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  flex-shrink: 0;
}

.wg-hero-tab {
  font-size: 12px;
  font-weight: 500;
  padding: 3px 8px;
  border-radius: 4px;
  color: var(--wg-muted);
  cursor: pointer;
  transition: background-color 140ms ease, color 140ms ease;
}

.wg-hero-tab:hover {
  color: var(--wg-text);
}

.wg-hero-tab.active {
  background: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text);
}

/* Stack all four tab panels in the same grid cell so the card locks to the tallest tab
   and never jumps vertically or horizontally when switching tabs. */
.wg-hero-stage {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
}

.wg-hero-body {
  grid-area: 1 / 1;
  padding: 12px 14px 14px;
  display: flex;
  flex-direction: column;
  gap: 10px;
  opacity: 0;
  visibility: hidden;
  pointer-events: none;
}

.wg-hero-body.active {
  opacity: 1;
  visibility: visible;
  pointer-events: auto;
}

.wg-hero-subbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 6px 10px;
  font-size: 12px;
  color: var(--wg-muted);
}

.wg-hero-sync {
  font-size: 11.5px;
  padding: 1px 7px;
  border-radius: 999px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  color: var(--wg-text);
}

.wg-commit-list,
.wg-merge-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
}

.wg-commit-row {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 10px;
  width: 100%;
  text-align: left;
  padding: 9px 10px;
  border: 1px solid var(--wg-border);
  border-radius: 7px;
  background: var(--wg-card-subtle);
  cursor: pointer;
  transition: border-color 140ms ease, background-color 140ms ease;
}

.wg-commit-row:hover {
  border-color: var(--wg-border-strong);
}

.wg-commit-row.selected {
  border-color: var(--wg-text);
  background: var(--wg-card-bg);
}

.wg-commit-left {
  display: flex;
  align-items: flex-start;
  gap: 9px;
  min-width: 0;
}

.wg-node {
  width: 8px;
  height: 8px;
  border-radius: 999px;
  margin-top: 5px;
  flex-shrink: 0;
  background: var(--wg-dot-muted);
}

.wg-node.merge {
  background: var(--wg-dot-active);
}

.wg-node.normal {
  background: var(--wg-dot-ok);
}

.wg-commit-text {
  min-width: 0;
}

.wg-commit-title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  font-size: 13px;
  font-weight: 500;
  color: var(--wg-text);
  line-height: 1.4;
}

.wg-commit-meta {
  font-size: 11.5px;
  color: var(--wg-muted);
  margin-top: 2px;
}

.wg-ref-tag {
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
  padding: 0 5px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
}

.wg-hash {
  font-family: var(--vp-font-family-mono);
  font-size: 11.5px;
  color: var(--wg-muted);
  flex-shrink: 0;
}

.wg-ai-box {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 10px 12px;
  border: 1px solid var(--wg-border);
  border-radius: 7px;
  background: var(--wg-card-subtle);
}

.wg-ai-label {
  font-size: 11px;
  font-weight: 600;
  color: var(--wg-muted);
}

.wg-ai-input {
  font-size: 13px;
  font-weight: 600;
  color: var(--wg-text);
  padding: 6px 9px;
  border: 1px solid var(--wg-border);
  border-radius: 6px;
  background: var(--wg-card-bg);
}

.wg-ai-bullets {
  margin: 0;
  padding-left: 18px;
  font-size: 12.5px;
  line-height: 1.65;
  color: var(--wg-text);
}

.wg-merge-row {
  padding: 8px 10px;
  border: 1px solid var(--wg-border);
  border-radius: 7px;
  background: var(--wg-card-subtle);
}

.wg-merge-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 4px;
}

.wg-merge-who {
  font-size: 11.5px;
  color: var(--wg-muted);
}

.wg-merge-desc {
  font-size: 12.5px;
  color: var(--wg-text);
  line-height: 1.5;
}

.wg-hero-detail {
  margin-top: auto;
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 6px 8px;
  padding-top: 9px;
  border-top: 1px solid var(--wg-border);
  font-size: 12px;
  line-height: 1.55;
  color: var(--wg-muted);
}

.wg-hero-detail-fixed {
  min-height: 48px;
  align-content: flex-start;
}

@media (max-width: 480px) {
  .wg-hero-bar {
    padding: 10px 12px;
  }

  .wg-hero-tabs {
    width: 100%;
    display: grid;
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }

  .wg-hero-tab {
    text-align: center;
    padding: 4px 6px;
  }

  .wg-hero-body {
    padding: 10px 12px 12px;
  }
}

.wg-detail-label {
  font-size: 11px;
  font-weight: 600;
  padding: 1px 6px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-badge-bg);
  color: var(--wg-text);
  flex-shrink: 0;
}
</style>
