<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useLocale } from '../i18n'

type DemoId = 'ai-summary' | 'mentor-merge' | 'project-workspace' | 'team-collab'

interface DemoMeta {
  id: DemoId
  index: string
  title: string
  durationMs: number
  footerText: string
  docLink: string
  docLabel: string
}

type DemoText = Pick<DemoMeta, 'title' | 'footerText' | 'docLabel'>

const { link, pick } = useLocale()

const T = {
  zh: {
    tabsAria: '核心工作流动画演示',
    play: '播放',
    pause: '暂停',
    playAria: '播放动画',
    pauseAria: '暂停动画',
    replay: '重播',
    replayAria: '重新播放',
    demos: {
      'ai-summary': {
        title: 'AI 提交摘要',
        footerText: '点击「自动摘要」自动分析正文与表格改动，离线可用，也可接入 OpenAI 兼容模型。',
        docLabel: '了解 AI 提交摘要',
      },
      'mentor-merge': {
        title: '导师返稿合并',
        footerText: '以送审版本为共同祖先做三方对比，把导师改动生成 Word 原生修订，并归档原始返稿。',
        docLabel: '了解返稿合并流程',
      },
      'project-workspace': {
        title: '多文档项目管理',
        footerText: '整套论文、标书或合同文件夹共用一个 Git 仓库，侧栏树形查看改动徽标并统一提交。',
        docLabel: '了解多文档项目',
      },
      'team-collab': {
        title: 'GitHub 多人协作',
        footerText: '直连 GitHub、Gitee 或自建 Gitea / GitLab，拉取同伴修改时转为原生修订，不覆盖本地稿。',
        docLabel: '了解远程协作指南',
      },
    } as Record<DemoId, DemoText>,
    status: {
      ai: {
        'aim-ai': '准备生成提交摘要',
        scanning: '正在提取正文与表格改动…',
        streaming: '正在流式填写提交说明…',
        'aim-submit': '确认提交本次快照',
        committed: '已保存快照 08d0383 · main',
      } as Record<string, string>,
      merge: {
        diverge: '识别送审基准与双线演进',
        compare: '三方对比生成原生修订合稿',
        'accept-1': '确认第 1 条导师新增修订',
        'accept-2': '确认第 2 条导师删改修订',
        merged: '合并完成 · 双父提交 08d0383',
      } as Record<string, string>,
      proj: {
        inspect: '扫描多文档项目改动状态',
        'select-ch3': '侧栏切换章节并汇总变更',
        'stage-all': '3 个文档准备统一提交',
        committing: '正在写入多文档原子快照…',
        synced: '项目快照 9c4e12a 已保存',
      } as Record<string, string>,
      collab: {
        fetch: '正在获取 GitHub 远程动态…',
        'pull-merge': '拉取同伴改动并转为 Word 修订',
        push: '正在推送合并结果至 origin/main…',
        synced: '已与 GitHub origin/main 同步',
      } as Record<string, string>,
    },
    ai: {
      titleFull: '完善第 3 章实验条件与图 3.2 误差棒',
      bullets: [
        '- 涉及章节：3.2 低温退火实验、3.3 结果对比分析',
        '- 补充对照组试样编号与热处理温度曲线参数',
        '- 更新表 3.1 样本均值与标准差，修正公式 (3-4) 符号',
      ],
      diffs: [
        { badge: '+', kind: 'add', section: '3.2 节', text: '补充 300 K–500 K 退火温度与对照组试样编号' },
        { badge: '~', kind: 'mod', section: '表 3.1', text: '更新三组平行样本均值与标准差实测值' },
        { badge: '~', kind: 'mod', section: '公式 (3-4)', text: '修正扩散系数符号与图 3.2 误差棒说明' },
      ],
      recentChanges: '正文近期改动',
      doc: '毕业论文.docx',
      scanningHint: '正在比对正文段落与表格 XML 结构…',
      detectedHint: '检测到 3 处正文与表格变更',
      extractedHint: '已提取 3 处结构化改动要点',
      dlgTitle: 'WordGit · 提交版本',
      titleLabel: '提交标题',
      analyzing: '分析差异…',
      generating: '生成中…',
      autoSummary: '自动摘要',
      aiSettings: 'AI 设置…',
      titlePlaceholder: '输入简洁标题，或点击右上角「自动摘要」',
      bodyLabel: '详细内容（可选）',
      bodyPlaceholder: '自动归纳涉及章节、图表与关键参数变更…',
      shortcut: 'Ctrl + Enter 快速提交',
      committed: '已提交 ✓',
      commit: '提交',
      cancel: '取消',
      toastA: '已保存快照',
      toastB: '历史仅存本机 Git 仓库',
    },
    merge: {
      graphTitle: '三方合并提交图',
      keepBranch: '自动保留原稿分支',
      svgAria: '三方修订合并分支演进图',
      baseTitle: 'a9d4e21 · 送审基准（一审初稿）',
      baseSub: '共同祖先 · 用于隔离双方改动',
      mentorTitle: 'f4e8102 · 导师返稿',
      mentorSub: '独立保留于 review/mentor',
      mergedTitle: '08d0383 · 已合并导师返稿（双父提交）',
      draftTitle: '修订合并草稿 · 等待逐条确认',
      mergedSub: '分支 main 已更新，本地改动与导师意见完整融合',
      draftSub: '不覆盖本地新写段落，仅以修订标记标出差异',
      paneTitle: 'Word 原生修订逐条确认',
      allConfirmed: '已全部确认 ✓',
      pending: (n: number) => `待确认 ${n} 条`,
      accepted: '已接受 ✓',
      accept: '接受修订',
      rev1Tag: '新增 · 张教授 · 第 3 页',
      rev1Text: '建议在此处增加与基准模型在 300 K 与 500 K 下的定量对比说明。',
      rev2Tag: '删除 · 张教授 · 第 4 页',
      rev2Text: '删去本段与第 1.2 节重复的文献背景综述，使实验讨论更紧凑。',
      toastA: '完成双父合并提交',
      toastB: '原始返稿已归档于',
    },
    proj: {
      sidebarTitle: 'WordGit · 项目侧栏',
      projectName: '毕业论文2026',
      treeMeta: '● WordGit 项目 · 共用单一 Git 仓库',
      files: {
        ch1: '第1章_绪论.docx',
        ch2: '第2章_研究方法.docx',
        ch3: '第3章_实验分析.docx',
        thesis: '毕业论文.docx',
        slides: '答辩PPT提纲.docx',
      },
      folder: '各章正文',
      badges: {
        synced: '已同步',
        syncedOk: '已同步 ✓',
        modified: '● 已修改',
        included: '已纳入 ✓',
        staged: '+ 待提交',
        untracked: '未跟踪',
      },
      changes: ['同步第 3 章汇总表编号与目录页码', '补充 300 K–500 K 退火数据与误差棒', '新增中期答辩结构大纲并纳入仓库'],
      dlgTitle: '项目概览与跨文档统一快照',
      allSynced: '全项目已同步 ✓',
      pendingDocs: (n: number) => `${n} 个文档待提交`,
      tracked: '跟踪文档',
      sharedBranch: '共享分支',
      uncommitted: '未提交改动',
      changeCount: (n: number) => `${n} 处`,
      footHint: '跨章节统一打快照，随时按项目回溯',
      savedBtn: '已保存项目快照 ✓',
      commitAll: '一键提交整个项目',
      toastA: '项目快照',
      toastB: '已写入 · 5 个文档共享同一分支与远程地址',
    },
    collab: {
      topoTitle: '团队远程同步拓扑',
      svgAria: 'GitHub 多人协作同步流程图',
      mate: '同伴 · 李同学',
      mateMerged: '已合入 b7f20a4',
      matePushed: '推送了第 4 章修改',
      local: '本机 WordGit',
      localSynced: '与远程完全同步 ✓',
      localReady: '准备推送 d2e91c0',
      localAhead: '本地有 ↑1 新提交',
      steps: {
        fetch: '1. 获取远程元数据（不改本地文件）',
        'pull-merge': '2. 拉取并生成 Word 修订，保留双方改动',
        push: '3. 推送合并版本 d2e91c0 至远程仓库',
        synced: '4. 团队成员随时一键拉取最新正稿',
      } as Record<string, string>,
      dlgTitle: '远程协作 · 零命令行推拉',
      pillSynced: 'origin/main 已同步 ✓',
      pillToPush: '↑1 待推送',
      fetched: '✓ 获取',
      fetching: '获取中…',
      pulled: '✓ 拉取合并',
      pull: '拉取',
      pushed: '✓ 已推送',
      push: '推送',
      remoteTag: '远程提交 · 李同学 · b7f20a4',
      remoteMerged: '修订已合入 ✓',
      remotePending: '待拉取 ↓1',
      remoteText: '补充第 4 章数值仿真算例、结果对比图与参考文献 [18–24]。',
      localTag: '本地提交 · 张同学 · 08d0383',
      pushedOk: '已推送 ✓',
      localPending: '待推送 ↑1',
      localText: '完善第 3 章实验条件与图 3.2 误差棒，与远程修订无损合并。',
      toastA: '已推送合并版本',
      toastB: '至',
      toastC: '团队进度完全一致',
    },
  },
  en: {
    tabsAria: 'Animated core workflow demos',
    play: 'Play',
    pause: 'Pause',
    playAria: 'Play animation',
    pauseAria: 'Pause animation',
    replay: 'Replay',
    replayAria: 'Replay animation',
    demos: {
      'ai-summary': {
        title: 'AI commit summary',
        footerText:
          'Click Auto Summary to analyze text and table changes. Works offline, or connect any OpenAI-compatible model.',
        docLabel: 'About AI commit summaries',
      },
      'mentor-merge': {
        title: 'Advisor feedback merge',
        footerText:
          'A three-way comparison against the version you sent turns your advisor’s edits into native Word tracked changes and archives the returned file.',
        docLabel: 'How feedback merging works',
      },
      'project-workspace': {
        title: 'Multi-document projects',
        footerText:
          'A whole thesis, proposal or contract folder shares one Git repository; the sidebar tree shows change badges and commits everything together.',
        docLabel: 'About multi-document projects',
      },
      'team-collab': {
        title: 'Team work on GitHub',
        footerText:
          'Connect to GitHub, Gitee or a self-hosted Gitea / GitLab. Teammates’ edits arrive as native tracked changes and never overwrite your draft.',
        docLabel: 'Remote collaboration guide',
      },
    } as Record<DemoId, DemoText>,
    status: {
      ai: {
        'aim-ai': 'Ready to summarize this commit',
        scanning: 'Extracting text and table changes…',
        streaming: 'Writing the commit message…',
        'aim-submit': 'Confirm this snapshot',
        committed: 'Snapshot 08d0383 saved · main',
      } as Record<string, string>,
      merge: {
        diverge: 'Finding the review base and both lines of work',
        compare: 'Three-way compare → tracked-changes draft',
        'accept-1': 'Confirming the advisor’s 1st insertion',
        'accept-2': 'Confirming the advisor’s 2nd deletion',
        merged: 'Merged · two-parent commit 08d0383',
      } as Record<string, string>,
      proj: {
        inspect: 'Scanning project documents for changes',
        'select-ch3': 'Switching chapters from the sidebar',
        'stage-all': '3 documents ready to commit together',
        committing: 'Writing an atomic multi-document snapshot…',
        synced: 'Project snapshot 9c4e12a saved',
      } as Record<string, string>,
      collab: {
        fetch: 'Fetching updates from GitHub…',
        'pull-merge': 'Pulling teammate edits as Word revisions',
        push: 'Pushing the merge to origin/main…',
        synced: 'In sync with GitHub origin/main',
      } as Record<string, string>,
    },
    ai: {
      titleFull: 'Refine Ch. 3 test conditions and Fig. 3.2 error bars',
      bullets: [
        '- Sections: 3.2 low-temperature annealing, 3.3 comparison of results',
        '- Added control-sample IDs and heat-treatment temperature profile',
        '- Updated Table 3.1 means and standard deviations; fixed notation in Eq. (3-4)',
      ],
      diffs: [
        { badge: '+', kind: 'add', section: 'Section 3.2', text: 'Added 300 K–500 K annealing temperatures and control-sample IDs' },
        { badge: '~', kind: 'mod', section: 'Table 3.1', text: 'Updated measured means and standard deviations for three parallel samples' },
        { badge: '~', kind: 'mod', section: 'Eq. (3-4)', text: 'Fixed the diffusion-coefficient symbol and the Fig. 3.2 error-bar note' },
      ],
      recentChanges: 'Recent changes',
      doc: 'thesis.docx',
      scanningHint: 'Comparing paragraphs and table XML…',
      detectedHint: '3 text and table changes detected',
      extractedHint: '3 structured change points extracted',
      dlgTitle: 'WordGit · Commit',
      titleLabel: 'Commit title',
      analyzing: 'Analyzing…',
      generating: 'Generating…',
      autoSummary: 'Auto Summary',
      aiSettings: 'AI Settings…',
      titlePlaceholder: 'Enter a short title, or click Auto Summary above',
      bodyLabel: 'Details (optional)',
      bodyPlaceholder: 'Summarizes affected sections, figures and key parameters…',
      shortcut: 'Ctrl + Enter to commit',
      committed: 'Committed ✓',
      commit: 'Commit',
      cancel: 'Cancel',
      toastA: 'Snapshot saved',
      toastB: 'history stays in your local Git repository',
    },
    merge: {
      graphTitle: 'Three-way merge graph',
      keepBranch: 'Returned draft kept as a branch',
      svgAria: 'Branch diagram of a three-way tracked-changes merge',
      baseTitle: 'a9d4e21 · Sent for review (1st draft)',
      baseSub: 'Common ancestor · separates both sides’ edits',
      mentorTitle: 'f4e8102 · Returned draft',
      mentorSub: 'Kept on review/mentor',
      mergedTitle: '08d0383 · Feedback merged (2 parents)',
      draftTitle: 'Merged draft · review each change',
      mergedSub: 'main now holds your edits plus the feedback',
      draftSub: 'Keeps new local text; marks diffs as revisions',
      paneTitle: 'Review native Word revisions',
      allConfirmed: 'All confirmed ✓',
      pending: (n: number) => `${n} to review`,
      accepted: 'Accepted ✓',
      accept: 'Accept',
      rev1Tag: 'Insertion · Prof. Zhang · page 3',
      rev1Text: 'Add a quantitative comparison with the baseline model at 300 K and 500 K here.',
      rev2Tag: 'Deletion · Prof. Zhang · page 4',
      rev2Text: 'Remove the literature background that repeats Section 1.2 to tighten the discussion.',
      toastA: 'Two-parent merge commit',
      toastB: 'created · returned draft archived on',
    },
    proj: {
      sidebarTitle: 'WordGit · Project Panel',
      projectName: 'Thesis 2026',
      treeMeta: '● WordGit project · one shared Git repository',
      files: {
        ch1: 'Ch1_Introduction.docx',
        ch2: 'Ch2_Methods.docx',
        ch3: 'Ch3_Experiments.docx',
        thesis: 'Thesis.docx',
        slides: 'Defense_Outline.docx',
      },
      folder: 'Chapters',
      badges: {
        synced: 'Synced',
        syncedOk: 'Synced ✓',
        modified: '● Modified',
        included: 'Added ✓',
        staged: '+ To commit',
        untracked: 'Untracked',
      },
      changes: [
        'Synced Chapter 3 table numbers and TOC page numbers',
        'Added 300 K–500 K annealing data and error bars',
        'Added a mid-term defense outline to the repository',
      ],
      dlgTitle: 'Project overview & cross-document snapshot',
      allSynced: 'Whole project synced ✓',
      pendingDocs: (n: number) => `${n} documents to commit`,
      tracked: 'Tracked',
      sharedBranch: 'Shared branch',
      uncommitted: 'Uncommitted',
      changeCount: (n: number) => `${n}`,
      footHint: 'One snapshot across chapters; roll back by project anytime',
      savedBtn: 'Project snapshot saved ✓',
      commitAll: 'Commit the whole project',
      toastA: 'Project snapshot',
      toastB: 'written · 5 documents share one branch and remote',
    },
    collab: {
      topoTitle: 'Team sync topology',
      svgAria: 'GitHub team collaboration sync diagram',
      mate: 'Teammate · Li',
      mateMerged: 'Merged b7f20a4',
      matePushed: 'Pushed Ch.4 edits',
      local: 'Local WordGit',
      localSynced: 'Fully synced ✓',
      localReady: 'To push: d2e91c0',
      localAhead: '↑1 local commit',
      steps: {
        fetch: '1. Fetch metadata only',
        'pull-merge': '2. Pull as revisions, keep both',
        push: '3. Push merged d2e91c0',
        synced: '4. Team pulls latest anytime',
      } as Record<string, string>,
      dlgTitle: 'Remote · push & pull without a terminal',
      pillSynced: 'origin/main synced ✓',
      pillToPush: '↑1 to push',
      fetched: '✓ Fetch',
      fetching: 'Fetching…',
      pulled: '✓ Pulled & merged',
      pull: 'Pull',
      pushed: '✓ Pushed',
      push: 'Push',
      remoteTag: 'Remote commit · Li · b7f20a4',
      remoteMerged: 'Revisions merged ✓',
      remotePending: 'To pull ↓1',
      remoteText: 'Added Chapter 4 simulation cases, comparison figures and references [18–24].',
      localTag: 'Local commit · Zhang · 08d0383',
      pushedOk: 'Pushed ✓',
      localPending: 'To push ↑1',
      localText: 'Refined Chapter 3 test conditions and Fig. 3.2 error bars, merged cleanly with the remote revisions.',
      toastA: 'Merged version',
      toastB: 'pushed to',
      toastC: 'the whole team is up to date',
    },
  },
}
const t = computed(() => pick(T))

const demoBase: Omit<DemoMeta, keyof DemoText>[] = [
  { id: 'ai-summary', index: '01', durationMs: 7800, docLink: '/guide/ai-commit-assistant' },
  { id: 'mentor-merge', index: '02', durationMs: 8200, docLink: '/guide/return-merge' },
  { id: 'project-workspace', index: '03', durationMs: 8000, docLink: '/guide/workspace-and-projects' },
  { id: 'team-collab', index: '04', durationMs: 8400, docLink: '/guide/collaboration' },
]

const demos = computed<DemoMeta[]>(() => demoBase.map((d) => ({ ...d, ...t.value.demos[d.id] })))

const activeId = ref<DemoId>('ai-summary')
const paused = ref(false)
const reducedMotion = ref(false)
const elapsedMs = ref(0)

const activeMeta = computed(() => demos.value.find((d) => d.id === activeId.value) ?? demos.value[0])
const progressPct = computed(() => {
  const dur = activeMeta.value.durationMs
  return Math.min(100, Math.max(0, (elapsedMs.value / dur) * 100))
})

/* ---------------- Demo 1: AI Commit Summary (0 -> 7800ms) ---------------- */
const aiTitleFull = computed(() => t.value.ai.titleFull)
const aiBodyFull = computed(() => t.value.ai.bullets.join('\n'))
const aiDiffItems = computed(() => t.value.ai.diffs)

const aiPhase = computed(() => {
  const t = elapsedMs.value
  if (t < 1100) return 'aim-ai'
  if (t < 2600) return 'scanning'
  if (t < 5600) return 'streaming'
  if (t < 6300) return 'aim-submit'
  return 'committed'
})

const aiScanIndex = computed(() => {
  const t = elapsedMs.value
  if (t < 1100) return -1
  if (t < 1600) return 0
  if (t < 2100) return 1
  if (t < 2600) return 2
  return 3
})

const aiTypedTitle = computed(() => {
  const t = elapsedMs.value
  if (t < 2600) return ''
  const ratio = Math.min(1, (t - 2600) / 1150)
  return aiTitleFull.value.slice(0, Math.round(aiTitleFull.value.length * ratio))
})

const aiTypedBody = computed(() => {
  const t = elapsedMs.value
  if (t < 3850) return ''
  const ratio = Math.min(1, (t - 3850) / 1650)
  return aiBodyFull.value.slice(0, Math.round(aiBodyFull.value.length * ratio))
})

const aiClickPulseAuto = computed(() => elapsedMs.value >= 860 && elapsedMs.value <= 1320)
const aiClickPulseSubmit = computed(() => elapsedMs.value >= 5960 && elapsedMs.value <= 6450)
const aiCommitted = computed(() => elapsedMs.value >= 6300)

const aiCursorStyle = computed(() => {
  const t = elapsedMs.value
  if (reducedMotion.value) return { opacity: '0', left: '78%', top: '86%' }
  if (t < 820) return { opacity: '1', left: '72%', top: '24%' }
  if (t < 5550) return { opacity: '0.88', left: '72%', top: '24%' }
  if (t < 6450) return { opacity: '1', left: '76%', top: '86%' }
  return { opacity: '0', left: '76%', top: '86%' }
})

/* ---------------- Demo 2: 3-Way Mentor Merge (0 -> 8200ms) ---------------- */
const mergePhase = computed(() => {
  const t = elapsedMs.value
  if (t < 1800) return 'diverge'
  if (t < 3200) return 'compare'
  if (t < 4700) return 'accept-1'
  if (t < 6100) return 'accept-2'
  return 'merged'
})

const mergeDiverged = computed(() => elapsedMs.value >= 450)
const mergeDraftReady = computed(() => elapsedMs.value >= 1850)
const mergeRev1Accepted = computed(() => elapsedMs.value >= 3850)
const mergeRev2Accepted = computed(() => elapsedMs.value >= 5250)
const mergeDone = computed(() => elapsedMs.value >= 6150)

const pendingRevCount = computed(() => {
  if (!mergeDraftReady.value) return 2
  let left = 2
  if (mergeRev1Accepted.value) left--
  if (mergeRev2Accepted.value) left--
  return left
})

/* ---------------- Demo 3: Multi-Doc Project Workspace (0 -> 8000ms) ---------------- */
const projPhase = computed(() => {
  const t = elapsedMs.value
  if (t < 1700) return 'inspect'
  if (t < 3500) return 'select-ch3'
  if (t < 5400) return 'stage-all'
  if (t < 6100) return 'committing'
  return 'synced'
})

const projFiles = computed(() => t.value.proj.files)
const projActiveFile = computed(() => (elapsedMs.value >= 1700 ? projFiles.value.ch3 : projFiles.value.thesis))
const projStagedCount = computed(() => {
  const t = elapsedMs.value
  if (t < 1700) return 1
  if (t < 3500) return 2
  return 3
})
const projClickCommit = computed(() => elapsedMs.value >= 5450 && elapsedMs.value <= 6100)
const projCommitted = computed(() => elapsedMs.value >= 6050)

const projectFiles = computed(() => {
  const f = projFiles.value
  const b = t.value.proj.badges
  const folder = t.value.proj.folder
  return [
    { name: f.ch1, folder, state: 'clean', badge: b.synced },
    { name: f.ch2, folder, state: 'clean', badge: b.synced },
    {
      name: f.ch3,
      folder,
      state: projCommitted.value ? 'clean' : 'dirty',
      badge: projCommitted.value ? b.syncedOk : b.modified,
    },
    {
      name: f.thesis,
      folder: '',
      state: projCommitted.value ? 'clean' : 'dirty',
      badge: projCommitted.value ? b.syncedOk : '● ↑2',
    },
    {
      name: f.slides,
      folder: '',
      state: projCommitted.value ? 'clean' : elapsedMs.value >= 3500 ? 'staged' : 'untracked',
      badge: projCommitted.value ? b.included : elapsedMs.value >= 3500 ? b.staged : b.untracked,
    },
  ]
})

const projectChanges = computed(() => {
  const f = projFiles.value
  const c = t.value.proj.changes
  return [
    { code: 'M', kind: 'mod', file: f.thesis, desc: c[0] },
    { code: 'M', kind: 'mod', file: f.ch3, desc: c[1] },
    { code: 'A', kind: 'add', file: f.slides, desc: c[2] },
  ]
})

/* ---------------- Demo 4: GitHub / Gitee Team Collaboration (0 -> 8400ms) ---------------- */
const collabPhase = computed(() => {
  const t = elapsedMs.value
  if (t < 2000) return 'fetch'
  if (t < 4300) return 'pull-merge'
  if (t < 6300) return 'push'
  return 'synced'
})

const collabFetched = computed(() => elapsedMs.value >= 1200)
const collabPulled = computed(() => elapsedMs.value >= 3600)
const collabPushing = computed(() => elapsedMs.value >= 4400 && elapsedMs.value < 6300)
const collabSynced = computed(() => elapsedMs.value >= 6300)

/* ---------------- Unified Live Status Pill ---------------- */
const liveStatusText = computed(() => {
  const s = t.value.status
  if (activeId.value === 'ai-summary') return s.ai[aiPhase.value]
  if (activeId.value === 'mentor-merge') return s.merge[mergePhase.value]
  if (activeId.value === 'project-workspace') return s.proj[projPhase.value]
  return s.collab[collabPhase.value]
})

const liveStatusOk = computed(() => {
  if (activeId.value === 'ai-summary') return aiCommitted.value
  if (activeId.value === 'mentor-merge') return mergeDone.value
  if (activeId.value === 'project-workspace') return projCommitted.value
  return collabSynced.value
})

/* ---------------- Animation Loop ---------------- */
let rafId: number | null = null
let lastTs = 0

function tick(ts: number) {
  if (!lastTs) lastTs = ts
  const dt = Math.min(80, ts - lastTs)
  lastTs = ts
  if (!paused.value && !reducedMotion.value) {
    const dur = activeMeta.value.durationMs
    elapsedMs.value = (elapsedMs.value + dt) % dur
  }
  rafId = window.requestAnimationFrame(tick)
}

function selectTab(id: DemoId) {
  activeId.value = id
  lastTs = 0
  if (reducedMotion.value) {
    elapsedMs.value = demoBase.find((d) => d.id === id)!.durationMs - 100
  } else {
    elapsedMs.value = 0
  }
}

function togglePause() {
  if (reducedMotion.value) {
    reducedMotion.value = false
    paused.value = false
    elapsedMs.value = 0
    lastTs = 0
    return
  }
  paused.value = !paused.value
  lastTs = 0
}

function restartDemo() {
  reducedMotion.value = false
  paused.value = false
  elapsedMs.value = 0
  lastTs = 0
}

onMounted(() => {
  if (typeof window !== 'undefined') {
    const mq = window.matchMedia('(prefers-reduced-motion: reduce)')
    if (mq.matches) {
      reducedMotion.value = true
      paused.value = true
      elapsedMs.value = activeMeta.value.durationMs - 100
    }
    rafId = window.requestAnimationFrame(tick)
  }
})

onUnmounted(() => {
  if (rafId !== null && typeof window !== 'undefined') {
    window.cancelAnimationFrame(rafId)
  }
})
</script>

<template>
  <div class="wg-wf-card">
    <div class="wg-wf-bar">
      <div class="wg-wf-tabs" role="tablist" :aria-label="t.tabsAria">
        <button
          v-for="item in demos"
          :key="item.id"
          type="button"
          role="tab"
          :aria-selected="activeId === item.id"
          class="wg-wf-tab"
          :class="{ active: activeId === item.id }"
          @click="selectTab(item.id)"
        >
          <span class="wg-wf-tab-idx">{{ item.index }}</span>
          <span>{{ item.title }}</span>
        </button>
      </div>

      <div class="wg-wf-controls">
        <div class="wg-wf-ctrl-group">
          <button
            type="button"
            class="wg-wf-ctrl-btn wg-wf-pause-btn"
            :aria-label="paused ? t.playAria : t.pauseAria"
            @click="togglePause"
          >
            <svg v-if="paused" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
              <path d="M4.5 3.2v9.6l8-4.8-8-4.8z" />
            </svg>
            <svg v-else viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
              <rect x="3.5" y="3" width="3.2" height="10" rx="0.8" />
              <rect x="9.3" y="3" width="3.2" height="10" rx="0.8" />
            </svg>
            <span>{{ paused ? t.play : t.pause }}</span>
          </button>
          <button type="button" class="wg-wf-ctrl-btn" :aria-label="t.replayAria" @click="restartDemo">
            <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M3 8a5 5 0 1 1 1.3 3.4" />
              <path d="M3 4.5V8h3.5" />
            </svg>
            <span>{{ t.replay }}</span>
          </button>
        </div>
        <span class="wg-wf-live-pill" :class="{ ok: liveStatusOk }">
          <span class="wg-wf-dot" aria-hidden="true" />
          <span class="wg-wf-live-text">{{ liveStatusText }}</span>
        </span>
      </div>
    </div>

    <div class="wg-wf-progress" aria-hidden="true">
      <div class="wg-wf-progress-fill" :style="{ width: `${progressPct}%` }" />
    </div>

    <!-- Stage 1: AI One-Click Commit Summary -->
    <div v-if="activeId === 'ai-summary'" class="wg-wf-stage wg-wf-ai-grid">
      <div class="wg-wf-subpane">
        <div class="wg-wf-subhead">
          <span class="wg-wf-subhead-title">{{ t.ai.recentChanges }}</span>
          <span class="wg-wf-chip">{{ t.ai.doc }}</span>
        </div>
        <div class="wg-wf-diff-list">
          <div
            v-for="(diff, i) in aiDiffItems"
            :key="diff.section"
            class="wg-wf-diff-row"
            :class="{
              scanning: aiPhase === 'scanning' && aiScanIndex === i,
              scanned: aiScanIndex > i || aiPhase === 'streaming' || aiPhase === 'aim-submit' || aiCommitted,
            }"
          >
            <span class="wg-wf-diff-badge" :class="diff.kind">{{ diff.badge }}</span>
            <div class="wg-wf-diff-copy">
              <div class="wg-wf-diff-sec">{{ diff.section }}</div>
              <div class="wg-wf-diff-txt">{{ diff.text }}</div>
            </div>
          </div>
        </div>
        <div class="wg-wf-subfoot">
          <span v-if="aiPhase === 'scanning'">{{ t.ai.scanningHint }}</span>
          <span v-else-if="aiPhase === 'aim-ai'">{{ t.ai.detectedHint }}</span>
          <span v-else>{{ t.ai.extractedHint }}</span>
        </div>
      </div>

      <div class="wg-wf-dialog">
        <div class="wg-wf-dlg-titlebar">
          <span class="wg-wf-dlg-brand">
            <span class="wg-wf-w-icon">W</span>
            {{ t.ai.dlgTitle }}
          </span>
          <span class="wg-wf-branch-pill">main</span>
        </div>

        <div class="wg-wf-dlg-body">
          <div class="wg-wf-field-head">
            <span class="wg-wf-label">{{ t.ai.titleLabel }}</span>
            <div class="wg-wf-inline-btns">
              <span
                class="wg-wf-mini-btn"
                :class="{
                  pulse: aiClickPulseAuto,
                  busy: aiPhase === 'scanning' || aiPhase === 'streaming',
                }"
              >
                <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <path d="M8 2.2l1.2 3.1 3.1 1.2-3.1 1.2L8 10.8 6.8 7.7 3.7 6.5l3.1-1.2L8 2.2z" />
                </svg>
                {{ aiPhase === 'scanning' ? t.ai.analyzing : aiPhase === 'streaming' ? t.ai.generating : t.ai.autoSummary }}
              </span>
              <span class="wg-wf-mini-btn muted">{{ t.ai.aiSettings }}</span>
            </div>
          </div>

          <div class="wg-wf-input" :class="{ focused: aiPhase === 'streaming' && aiTypedBody.length === 0 }">
            <span v-if="aiTypedTitle">{{ aiTypedTitle }}</span>
            <span v-else class="wg-wf-placeholder">{{ t.ai.titlePlaceholder }}</span>
            <span v-if="aiPhase === 'streaming' && aiTypedBody.length === 0" class="wg-wf-caret" />
          </div>

          <div class="wg-wf-field-head" style="margin-top: 10px">
            <span class="wg-wf-label">{{ t.ai.bodyLabel }}</span>
          </div>

          <div class="wg-wf-textarea" :class="{ focused: aiPhase === 'streaming' && aiTypedBody.length > 0 }">
            <template v-if="aiTypedBody">
              <span>{{ aiTypedBody }}</span>
              <span v-if="aiPhase === 'streaming' && aiTypedBody.length < aiBodyFull.length" class="wg-wf-caret" />
            </template>
            <span v-else class="wg-wf-placeholder">{{ t.ai.bodyPlaceholder }}</span>
          </div>

          <div class="wg-wf-dlg-foot">
            <span class="wg-wf-shortcut">{{ t.ai.shortcut }}</span>
            <div class="wg-wf-dlg-actions">
              <span
                class="wg-wf-submit-btn"
                :class="{
                  ready: aiTypedTitle.length > 0,
                  pulse: aiClickPulseSubmit,
                  done: aiCommitted,
                }"
              >
                {{ aiCommitted ? t.ai.committed : t.ai.commit }}
              </span>
              <span class="wg-wf-cancel-btn">{{ t.ai.cancel }}</span>
            </div>
          </div>

          <div class="wg-wf-toast" :class="{ visible: aiCommitted }">
            <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M3.5 8.2l3 3 6-6.2" />
            </svg>
            <span>{{ t.ai.toastA }} <code>08d0383</code> · <code>main</code> · {{ t.ai.toastB }}</span>
          </div>
        </div>

        <div class="wg-wf-cursor" :style="aiCursorStyle" aria-hidden="true">
          <svg viewBox="0 0 20 20" fill="currentColor">
            <path d="M4 2.5l11.5 8.2-4.8 1.1-2.5 4.7L4 2.5z" />
          </svg>
        </div>
      </div>
    </div>

    <!-- Stage 2: 3-Way Mentor Return Merge -->
    <div v-else-if="activeId === 'mentor-merge'" class="wg-wf-stage wg-wf-merge-grid">
      <div class="wg-wf-subpane wg-wf-graph-pane">
        <div class="wg-wf-subhead">
          <span class="wg-wf-subhead-title">{{ t.merge.graphTitle }}</span>
          <span class="wg-wf-chip">{{ t.merge.keepBranch }}</span>
        </div>

        <svg class="wg-wf-svg" viewBox="0 0 408 264" role="img" :aria-label="t.merge.svgAria">
          <line x1="84" y1="224" x2="84" y2="132" class="wg-g-line main" :class="{ drawn: mergeDiverged }" />
          <path d="M 84 224 C 84 186, 174 186, 174 132" class="wg-g-line mentor" :class="{ drawn: mergeDiverged }" />
          <line x1="84" y1="132" x2="84" y2="46" class="wg-g-line merge-ray" :class="{ active: mergeDraftReady, solid: mergeDone }" />
          <path d="M 174 132 C 174 88, 84 90, 84 46" class="wg-g-line merge-ray mentor-ray" :class="{ active: mergeDraftReady, solid: mergeDone }" />

          <circle cx="84" cy="224" r="6.5" class="wg-g-node base" />
          <text x="104" y="219" class="wg-g-title">{{ t.merge.baseTitle }}</text>
          <text x="104" y="236" class="wg-g-sub">{{ t.merge.baseSub }}</text>

          <g class="wg-g-group" :class="{ visible: mergeDiverged }">
            <circle cx="84" cy="132" r="6.5" class="wg-g-node main" />
            <text x="18" y="128" class="wg-g-lane main">main</text>
            <text x="18" y="143" class="wg-g-lane-sub">6cc1b79</text>
          </g>

          <g class="wg-g-group" :class="{ visible: mergeDiverged }">
            <circle cx="174" cy="132" r="6.5" class="wg-g-node mentor" />
            <text x="192" y="127" class="wg-g-title">{{ t.merge.mentorTitle }}</text>
            <text x="192" y="144" class="wg-g-sub">{{ t.merge.mentorSub }}</text>
          </g>

          <g class="wg-g-group" :class="{ visible: mergeDraftReady }">
            <circle cx="84" cy="46" r="8" class="wg-g-node" :class="mergeDone ? 'merged' : 'pending'" />
            <text x="104" y="41" class="wg-g-title">
              {{ mergeDone ? t.merge.mergedTitle : t.merge.draftTitle }}
            </text>
            <text x="104" y="59" class="wg-g-sub">
              {{ mergeDone ? t.merge.mergedSub : t.merge.draftSub }}
            </text>
          </g>
        </svg>
      </div>

      <div class="wg-wf-dialog wg-wf-review-pane">
        <div class="wg-wf-dlg-titlebar">
          <span class="wg-wf-dlg-brand">
            <span class="wg-wf-w-icon">W</span>
            {{ t.merge.paneTitle }}
          </span>
          <span class="wg-wf-branch-pill" :class="{ ok: pendingRevCount === 0 }">
            {{ pendingRevCount === 0 ? t.merge.allConfirmed : t.merge.pending(pendingRevCount) }}
          </span>
        </div>

        <div class="wg-wf-dlg-body wg-wf-rev-list">
          <div class="wg-wf-rev-card" :class="{ visible: mergeDraftReady, accepted: mergeRev1Accepted }">
            <div class="wg-wf-rev-top">
              <span class="wg-wf-rev-tag ins">{{ t.merge.rev1Tag }}</span>
              <span class="wg-wf-rev-btn" :class="{ done: mergeRev1Accepted }">
                {{ mergeRev1Accepted ? t.merge.accepted : t.merge.accept }}
              </span>
            </div>
            <p class="wg-wf-rev-quote ins">
              {{ t.merge.rev1Text }}
            </p>
          </div>

          <div class="wg-wf-rev-card" :class="{ visible: mergeDraftReady, accepted: mergeRev2Accepted }">
            <div class="wg-wf-rev-top">
              <span class="wg-wf-rev-tag del">{{ t.merge.rev2Tag }}</span>
              <span class="wg-wf-rev-btn" :class="{ done: mergeRev2Accepted }">
                {{ mergeRev2Accepted ? t.merge.accepted : t.merge.accept }}
              </span>
            </div>
            <p class="wg-wf-rev-quote del">
              {{ t.merge.rev2Text }}
            </p>
          </div>

          <div class="wg-wf-toast" :class="{ visible: mergeDone }">
            <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M3.5 8.2l3 3 6-6.2" />
            </svg>
            <span>{{ t.merge.toastA }} <code>08d0383</code> · {{ t.merge.toastB }} <code>review/mentor</code></span>
          </div>
        </div>
      </div>
    </div>

    <!-- Stage 3: Multi-Document Project Workspace -->
    <div v-else-if="activeId === 'project-workspace'" class="wg-wf-stage wg-wf-proj-grid">
      <div class="wg-wf-subpane">
        <div class="wg-wf-subhead">
          <span class="wg-wf-subhead-title">{{ t.proj.sidebarTitle }}</span>
          <span class="wg-wf-chip">{{ t.proj.projectName }}</span>
        </div>

        <div class="wg-wf-tree">
          <div class="wg-wf-tree-meta">
            <span class="wg-wf-tree-ok">{{ t.proj.treeMeta }}</span>
          </div>
          <div
            v-for="file in projectFiles"
            :key="file.name"
            class="wg-wf-tree-row"
            :class="{
              active: file.name === projActiveFile,
              nested: file.folder !== '',
            }"
          >
            <span class="wg-wf-doc-ic">W</span>
            <span class="wg-wf-tree-name">{{ file.name }}</span>
            <span class="wg-wf-tree-badge" :class="file.state">{{ file.badge }}</span>
          </div>
        </div>

        <div class="wg-wf-subfoot wg-wf-open-tabs">
          <span class="wg-wf-tab-chip" :class="{ current: projActiveFile === projFiles.thesis }">{{ projFiles.thesis }}</span>
          <span class="wg-wf-tab-chip" :class="{ current: projActiveFile === projFiles.ch3 }">{{ projFiles.ch3 }}</span>
        </div>
      </div>

      <div class="wg-wf-dialog">
        <div class="wg-wf-dlg-titlebar">
          <span class="wg-wf-dlg-brand">
            <span class="wg-wf-w-icon">W</span>
            {{ t.proj.dlgTitle }}
          </span>
          <span class="wg-wf-branch-pill" :class="{ ok: projCommitted }">
            {{ projCommitted ? t.proj.allSynced : t.proj.pendingDocs(projStagedCount) }}
          </span>
        </div>

        <div class="wg-wf-dlg-body wg-wf-proj-body">
          <div class="wg-wf-stat-row">
            <div class="wg-wf-stat-box">
              <span class="wg-wf-stat-k">{{ t.proj.tracked }}</span>
              <span class="wg-wf-stat-v">{{ projCommitted ? '5 / 5' : '4 / 5' }}</span>
            </div>
            <div class="wg-wf-stat-box">
              <span class="wg-wf-stat-k">{{ t.proj.sharedBranch }}</span>
              <span class="wg-wf-stat-v mono">main</span>
            </div>
            <div class="wg-wf-stat-box">
              <span class="wg-wf-stat-k">{{ t.proj.uncommitted }}</span>
              <span class="wg-wf-stat-v" :class="{ ok: projCommitted }">{{ projCommitted ? '0' : t.proj.changeCount(projStagedCount) }}</span>
            </div>
          </div>

          <div class="wg-wf-change-list">
            <div
              v-for="(item, idx) in projectChanges"
              :key="item.file"
              class="wg-wf-change-row"
              :class="{
                visible: idx < projStagedCount,
                done: projCommitted,
              }"
            >
              <span class="wg-wf-diff-badge" :class="item.kind">{{ item.code }}</span>
              <div class="wg-wf-change-copy">
                <div class="wg-wf-diff-sec">{{ item.file }}</div>
                <div class="wg-wf-diff-txt">{{ item.desc }}</div>
              </div>
            </div>
          </div>

          <div class="wg-wf-dlg-foot">
            <span class="wg-wf-shortcut">{{ t.proj.footHint }}</span>
            <span
              class="wg-wf-submit-btn"
              :class="{
                ready: projStagedCount >= 3,
                pulse: projClickCommit,
                done: projCommitted,
              }"
            >
              {{ projCommitted ? t.proj.savedBtn : t.proj.commitAll }}
            </span>
          </div>

          <div class="wg-wf-toast" :class="{ visible: projCommitted }">
            <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M3.5 8.2l3 3 6-6.2" />
            </svg>
            <span>{{ t.proj.toastA }} <code>9c4e12a</code> {{ t.proj.toastB }}</span>
          </div>
        </div>
      </div>
    </div>

    <!-- Stage 4: GitHub / Gitee Team Collaboration -->
    <div v-else class="wg-wf-stage wg-wf-collab-grid">
      <div class="wg-wf-subpane wg-wf-graph-pane">
        <div class="wg-wf-subhead">
          <span class="wg-wf-subhead-title">{{ t.collab.topoTitle }}</span>
          <span class="wg-wf-chip">GitHub · origin/main</span>
        </div>

        <svg class="wg-wf-svg wg-wf-collab-svg" viewBox="0 0 400 258" role="img" :aria-label="t.collab.svgAria">
          <!-- Connection curves: Teammate -> Remote -> Local -->
          <path
            d="M 294 74 C 254 74, 240 120, 200 124"
            class="wg-g-line mentor"
            :class="{ drawn: collabFetched }"
          />
          <!-- Remote -> Local (Pull) -->
          <path
            d="M 200 132 C 156 132, 146 168, 106 176"
            class="wg-g-line main"
            :class="{ drawn: collabPhase !== 'fetch' }"
          />
          <!-- Local -> Remote (Push return arc) -->
          <path
            d="M 106 196 C 166 218, 224 196, 200 144"
            class="wg-g-line merge-ray"
            :class="{ active: collabPushing || collabSynced, solid: collabSynced }"
          />

          <!-- Top-right node: Teammate -->
          <rect x="268" y="34" width="116" height="58" rx="8" class="wg-c-box" :class="{ active: collabFetched && !collabSynced }" />
          <text x="282" y="57" class="wg-g-title">{{ t.collab.mate }}</text>
          <text x="282" y="76" class="wg-g-sub">{{ collabPulled ? t.collab.mateMerged : t.collab.matePushed }}</text>

          <!-- Center node: GitHub / Gitee Remote -->
          <rect x="134" y="100" width="132" height="52" rx="8" class="wg-c-box remote" :class="{ synced: collabSynced }" />
          <text x="200" y="122" text-anchor="middle" class="wg-g-title">GitHub / Gitee</text>
          <text x="200" y="139" text-anchor="middle" class="wg-g-sub">
            {{ collabSynced ? 'origin/main · d2e91c0' : 'origin/main · ↓1 / ↑1' }}
          </text>

          <!-- Bottom-left node: Local Word -->
          <rect x="16" y="158" width="124" height="58" rx="8" class="wg-c-box" :class="{ active: collabPhase === 'pull-merge' || collabPushing, synced: collabSynced }" />
          <text x="30" y="181" class="wg-g-title">{{ t.collab.local }}</text>
          <text x="30" y="200" class="wg-g-sub">
            {{ collabSynced ? t.collab.localSynced : collabPulled ? t.collab.localReady : t.collab.localAhead }}
          </text>

          <!-- Status pill callout on bottom-right -->
          <text x="218" y="220" class="wg-g-sub">
            {{ t.collab.steps[collabPhase] }}
          </text>
        </svg>
      </div>

      <div class="wg-wf-dialog">
        <div class="wg-wf-dlg-titlebar">
          <span class="wg-wf-dlg-brand">
            <span class="wg-wf-w-icon">W</span>
            {{ t.collab.dlgTitle }}
          </span>
          <span class="wg-wf-branch-pill" :class="{ ok: collabSynced }">
            {{ collabSynced ? t.collab.pillSynced : collabPulled ? t.collab.pillToPush : '↓1 · ↑1' }}
          </span>
        </div>

        <div class="wg-wf-dlg-body wg-wf-collab-body">
          <div class="wg-wf-sync-bar">
            <span class="wg-wf-sync-btn" :class="{ active: collabPhase === 'fetch', done: collabFetched }">
              {{ collabFetched ? t.collab.fetched : t.collab.fetching }}
            </span>
            <span class="wg-wf-sync-btn" :class="{ active: collabPhase === 'pull-merge', done: collabPulled }">
              {{ collabPulled ? t.collab.pulled : t.collab.pull }}
            </span>
            <span class="wg-wf-sync-btn" :class="{ active: collabPhase === 'push', done: collabSynced }">
              {{ collabSynced ? t.collab.pushed : t.collab.push }}
            </span>
          </div>

          <div class="wg-wf-rev-card visible" :class="{ accepted: collabPulled }">
            <div class="wg-wf-rev-top">
              <span class="wg-wf-rev-tag ins">{{ t.collab.remoteTag }}</span>
              <span class="wg-wf-rev-btn" :class="{ done: collabPulled }">
                {{ collabPulled ? t.collab.remoteMerged : t.collab.remotePending }}
              </span>
            </div>
            <p class="wg-wf-rev-quote">
              {{ t.collab.remoteText }}
            </p>
          </div>

          <div class="wg-wf-rev-card visible" :class="{ accepted: collabSynced }">
            <div class="wg-wf-rev-top">
              <span class="wg-wf-rev-tag local">{{ t.collab.localTag }}</span>
              <span class="wg-wf-rev-btn" :class="{ done: collabSynced }">
                {{ collabSynced ? t.collab.pushedOk : t.collab.localPending }}
              </span>
            </div>
            <p class="wg-wf-rev-quote">
              {{ t.collab.localText }}
            </p>
          </div>

          <div class="wg-wf-toast" :class="{ visible: collabSynced }">
            <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M3.5 8.2l3 3 6-6.2" />
            </svg>
            <span>{{ t.collab.toastA }} <code>d2e91c0</code> {{ t.collab.toastB }} <code>GitHub</code> · {{ t.collab.toastC }}</span>
          </div>
        </div>
      </div>
    </div>

    <div class="wg-wf-foot">
      <span>{{ activeMeta.footerText }}</span>
      <a :href="link(activeMeta.docLink)">{{ activeMeta.docLabel }} →</a>
    </div>
  </div>
</template>

<style scoped>
.wg-wf-card {
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
  --wf-blue: #2563eb;
  --wf-blue-soft: rgba(37, 99, 235, 0.1);
  --wf-green: #15803d;
  --wf-green-soft: rgba(22, 163, 74, 0.1);
  --wf-red: #b91c1c;
  --wf-red-soft: rgba(220, 38, 38, 0.09);
  --wf-amber: #b45309;
  --wf-amber-soft: rgba(217, 119, 6, 0.12);
}

:global(.dark) .wg-wf-card {
  --wf-blue: #60a5fa;
  --wf-blue-soft: rgba(96, 165, 250, 0.14);
  --wf-green: #4ade80;
  --wf-green-soft: rgba(74, 222, 128, 0.13);
  --wf-red: #f87171;
  --wf-red-soft: rgba(248, 113, 113, 0.13);
  --wf-amber: #fbbf24;
  --wf-amber-soft: rgba(251, 191, 36, 0.14);
}

.wg-wf-bar {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 8px;
  padding: 10px 14px;
  background: var(--wg-card-subtle);
  border-bottom: 1px solid var(--wg-border);
}

.wg-wf-tabs {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.wg-wf-tab {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 5px 11px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--vp-c-text-2);
  font-size: 12.5px;
  font-weight: 500;
  cursor: pointer;
  white-space: nowrap;
  transition: border-color 140ms ease, background-color 140ms ease, color 140ms ease;
}

.wg-wf-tab:hover {
  border-color: var(--wg-border-strong);
  color: var(--wg-text);
}

.wg-wf-tab.active {
  background: var(--vp-button-brand-bg);
  border-color: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text);
}

.wg-wf-tab-idx {
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
  opacity: 0.72;
}

.wg-wf-controls {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 10px;
}

.wg-wf-ctrl-group {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  flex-shrink: 0;
}

.wg-wf-live-pill {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
  font-size: 12px;
  color: var(--wg-muted);
  padding: 4px 10px;
  border-radius: 999px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
}

.wg-wf-live-text {
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.wg-wf-live-pill.ok {
  color: var(--wf-green);
  border-color: var(--wf-green-soft);
  background: var(--wf-green-soft);
}

.wg-wf-dot {
  width: 6px;
  height: 6px;
  border-radius: 999px;
  flex-shrink: 0;
  background: var(--wf-blue);
}

.wg-wf-live-pill.ok .wg-wf-dot {
  background: var(--wf-green);
}

.wg-wf-ctrl-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 4px;
  padding: 4px 9px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
  font-size: 12px;
  cursor: pointer;
  white-space: nowrap;
  flex-shrink: 0;
  transition: border-color 140ms ease;
}

.wg-wf-pause-btn {
  min-width: 76px;
}

.wg-wf-ctrl-btn:hover {
  border-color: var(--wg-border-strong);
}

.wg-wf-ctrl-btn svg {
  width: 12px;
  height: 12px;
}

.wg-wf-progress {
  height: 2px;
  width: 100%;
  background: var(--wg-border);
}

.wg-wf-progress-fill {
  height: 100%;
  background: var(--wg-text);
  opacity: 0.55;
  transition: width 70ms linear;
}

/* ---------- Stage Layout ---------- */
.wg-wf-stage {
  display: grid;
  gap: 16px;
  padding: 18px;
  background: var(--wg-card-subtle);
  min-height: 368px;
  align-items: stretch;
}

.wg-wf-ai-grid {
  grid-template-columns: minmax(0, 0.85fr) minmax(0, 1.35fr);
}

.wg-wf-merge-grid,
.wg-wf-collab-grid {
  grid-template-columns: minmax(0, 1.05fr) minmax(0, 1fr);
}

.wg-wf-proj-grid {
  grid-template-columns: minmax(0, 0.9fr) minmax(0, 1.2fr);
}

@media (max-width: 820px) {
  .wg-wf-ai-grid,
  .wg-wf-merge-grid,
  .wg-wf-proj-grid,
  .wg-wf-collab-grid {
    grid-template-columns: 1fr;
    min-height: 0;
  }
}

.wg-wf-subpane,
.wg-wf-dialog {
  position: relative;
  display: flex;
  flex-direction: column;
  border: 1px solid var(--wg-border);
  border-radius: 8px;
  background: var(--wg-card-bg);
  overflow: hidden;
  min-width: 0;
}

.wg-wf-subhead,
.wg-wf-dlg-titlebar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  padding: 9px 13px;
  border-bottom: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  font-size: 12.5px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-wf-chip,
.wg-wf-branch-pill {
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
  font-weight: 500;
  padding: 2px 7px;
  border-radius: 5px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-muted);
}

.wg-wf-branch-pill.ok {
  color: var(--wf-green);
  border-color: var(--wf-green-soft);
  background: var(--wf-green-soft);
}

/* ---------- Demo 1: Diff list + Commit Dialog ---------- */
.wg-wf-diff-list {
  flex: 1;
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 12px;
}

.wg-wf-diff-row {
  display: flex;
  align-items: flex-start;
  gap: 9px;
  padding: 9px 10px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  transition: border-color 220ms ease, background-color 220ms ease, transform 220ms ease;
}

.wg-wf-diff-row.scanning {
  border-color: var(--wf-blue);
  background: var(--wf-blue-soft);
  transform: translateX(2px);
}

.wg-wf-diff-row.scanned {
  border-color: var(--wg-border-strong);
}

.wg-wf-diff-badge {
  width: 18px;
  height: 18px;
  border-radius: 4px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  font-family: var(--vp-font-family-mono);
  font-size: 11.5px;
  font-weight: 700;
  flex-shrink: 0;
  margin-top: 1px;
}

.wg-wf-diff-badge.add {
  background: var(--wf-green-soft);
  color: var(--wf-green);
}

.wg-wf-diff-badge.mod {
  background: var(--wf-blue-soft);
  color: var(--wf-blue);
}

.wg-wf-diff-copy,
.wg-wf-change-copy {
  min-width: 0;
}

.wg-wf-diff-sec {
  font-size: 12px;
  font-weight: 600;
  color: var(--wg-text);
  line-height: 1.3;
}

.wg-wf-diff-txt {
  margin-top: 2px;
  font-size: 12px;
  line-height: 1.45;
  color: var(--wg-muted);
}

.wg-wf-subfoot {
  padding: 8px 13px;
  border-top: 1px solid var(--wg-border);
  font-size: 11.5px;
  color: var(--wg-muted);
  background: var(--wg-card-subtle);
}

.wg-wf-dlg-brand {
  display: inline-flex;
  align-items: center;
  gap: 7px;
}

.wg-wf-w-icon {
  width: 18px;
  height: 18px;
  border-radius: 4px;
  background: #1d4ed8;
  color: #ffffff;
  font-size: 11px;
  font-weight: 700;
  display: inline-flex;
  align-items: center;
  justify-content: center;
}

.wg-wf-dlg-body {
  flex: 1;
  display: flex;
  flex-direction: column;
  padding: 12px 14px;
}

.wg-wf-field-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-bottom: 6px;
}

.wg-wf-label {
  font-size: 12px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-wf-inline-btns {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.wg-wf-mini-btn {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 3px 9px;
  border-radius: 5px;
  border: 1px solid var(--wg-border-strong);
  background: var(--wg-card-subtle);
  color: var(--wg-text);
  font-size: 11.5px;
  font-weight: 500;
  transition: transform 150ms ease, border-color 180ms ease, background-color 180ms ease, color 180ms ease;
}

.wg-wf-mini-btn svg {
  width: 12px;
  height: 12px;
}

.wg-wf-mini-btn.muted {
  border-color: var(--wg-border);
  color: var(--wg-muted);
}

.wg-wf-mini-btn.pulse {
  transform: scale(0.95);
  border-color: var(--wf-blue);
  background: var(--wf-blue-soft);
  color: var(--wf-blue);
}

.wg-wf-mini-btn.busy {
  border-color: var(--wf-blue);
  color: var(--wf-blue);
}

.wg-wf-input,
.wg-wf-textarea {
  border: 1px solid var(--wg-border);
  border-radius: 6px;
  background: var(--wg-card-subtle);
  color: var(--wg-text);
  font-size: 12.5px;
  line-height: 1.55;
  padding: 7px 10px;
  transition: border-color 180ms ease;
}

.wg-wf-input {
  min-height: 34px;
  display: flex;
  align-items: center;
}

.wg-wf-textarea {
  min-height: 90px;
  white-space: pre-line;
  flex: 1;
}

.wg-wf-input.focused,
.wg-wf-textarea.focused {
  border-color: var(--wf-blue);
}

.wg-wf-placeholder {
  color: var(--vp-c-text-3);
  font-size: 12px;
}

.wg-wf-caret {
  display: inline-block;
  width: 1.5px;
  height: 13px;
  background: var(--wf-blue);
  margin-left: 2px;
  vertical-align: -2px;
}

.wg-wf-dlg-foot {
  margin-top: 10px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}

.wg-wf-shortcut {
  font-size: 11.5px;
  color: var(--vp-c-text-3);
}

.wg-wf-dlg-actions {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.wg-wf-submit-btn {
  padding: 4px 14px;
  border-radius: 5px;
  font-size: 12px;
  font-weight: 600;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  color: var(--wg-muted);
  white-space: nowrap;
  transition: transform 150ms ease, background-color 180ms ease, color 180ms ease, border-color 180ms ease;
}

.wg-wf-submit-btn.ready {
  background: var(--vp-button-brand-bg);
  border-color: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text);
}

.wg-wf-submit-btn.pulse {
  transform: scale(0.94);
}

.wg-wf-submit-btn.done {
  background: var(--wf-green-soft);
  border-color: var(--wf-green);
  color: var(--wf-green);
}

.wg-wf-cancel-btn {
  padding: 4px 11px;
  border-radius: 5px;
  font-size: 12px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-muted);
}

.wg-wf-toast {
  margin-top: 10px;
  display: flex;
  align-items: center;
  gap: 7px;
  padding: 7px 10px;
  border-radius: 6px;
  border: 1px solid var(--wf-green-soft);
  background: var(--wf-green-soft);
  color: var(--wf-green);
  font-size: 12px;
  font-weight: 500;
  opacity: 0;
  transform: translateY(4px);
  transition: opacity 240ms ease, transform 240ms ease;
}

.wg-wf-toast.visible {
  opacity: 1;
  transform: translateY(0);
}

.wg-wf-toast svg {
  width: 14px;
  height: 14px;
  flex-shrink: 0;
}

.wg-wf-toast code {
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
  padding: 1px 4px;
  border-radius: 4px;
  background: rgba(128, 128, 128, 0.14);
  color: inherit;
}

.wg-wf-cursor {
  position: absolute;
  width: 18px;
  height: 18px;
  color: var(--wg-text);
  pointer-events: none;
  filter: drop-shadow(0 2px 4px rgba(0, 0, 0, 0.35));
  transition: left 520ms cubic-bezier(0.22, 1, 0.36, 1), top 520ms cubic-bezier(0.22, 1, 0.36, 1), opacity 220ms ease;
}

/* ---------- Demo 2 & 4: SVG Graphs + Review Cards ---------- */
.wg-wf-graph-pane {
  justify-content: space-between;
}

.wg-wf-svg {
  width: 100%;
  height: 264px;
  display: block;
  padding: 6px 8px;
}

.wg-g-line {
  fill: none;
  stroke-width: 2.2;
  stroke-linecap: round;
  opacity: 0.22;
  transition: opacity 360ms ease, stroke-dasharray 360ms ease;
}

.wg-g-line.main {
  stroke: var(--wf-blue);
}

.wg-g-line.mentor {
  stroke: var(--wf-green);
}

.wg-g-line.drawn {
  opacity: 0.92;
}

.wg-g-line.merge-ray {
  stroke: var(--wf-blue);
  stroke-dasharray: 5 5;
  opacity: 0;
}

.wg-g-line.mentor-ray {
  stroke: var(--wf-green);
}

.wg-g-line.merge-ray.active {
  opacity: 0.78;
}

.wg-g-line.merge-ray.solid {
  stroke-dasharray: none;
  opacity: 0.95;
}

.wg-g-group {
  opacity: 0.28;
  transition: opacity 320ms ease;
}

.wg-g-group.visible {
  opacity: 1;
}

.wg-g-node {
  stroke: var(--wg-card-bg);
  stroke-width: 2.5;
}

.wg-g-node.base {
  fill: var(--wf-amber);
}

.wg-g-node.main {
  fill: var(--wf-blue);
}

.wg-g-node.mentor {
  fill: var(--wf-green);
}

.wg-g-node.pending {
  fill: var(--wg-card-bg);
  stroke: var(--wf-blue);
  stroke-width: 2.5;
}

.wg-g-node.merged {
  fill: var(--wf-green);
}

.wg-g-title {
  fill: var(--wg-text);
  font-size: 12px;
  font-weight: 600;
  font-family: var(--vp-font-family-base);
}

.wg-g-sub {
  fill: var(--vp-c-text-2);
  font-size: 11px;
  font-family: var(--vp-font-family-base);
}

:global(.dark) .wg-g-sub {
  fill: #b8b8c2;
}

.wg-g-lane {
  fill: var(--wf-blue);
  font-size: 11px;
  font-weight: 700;
  font-family: var(--vp-font-family-mono);
}

.wg-g-lane-sub {
  fill: var(--wg-muted);
  font-size: 10.5px;
  font-family: var(--vp-font-family-mono);
}

.wg-c-box {
  fill: var(--wg-card-subtle);
  stroke: var(--wg-border-strong);
  stroke-width: 1.2;
  transition: stroke 260ms ease, fill 260ms ease;
}

.wg-c-box.remote {
  fill: var(--wg-card-bg);
}

.wg-c-box.active {
  stroke: var(--wf-blue);
}

.wg-c-box.synced {
  stroke: var(--wf-green);
}

.wg-wf-rev-list,
.wg-wf-collab-body,
.wg-wf-proj-body {
  gap: 10px;
  justify-content: space-between;
}

.wg-wf-rev-card {
  padding: 10px 12px;
  border-radius: 7px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  opacity: 0.56;
  transform: translateY(3px);
  transition: opacity 280ms ease, transform 280ms ease, border-color 240ms ease, background-color 240ms ease;
}

.wg-wf-rev-card.visible {
  opacity: 1;
  transform: translateY(0);
}

.wg-wf-rev-card.accepted {
  border-color: var(--wf-green-soft);
  background: var(--wf-green-soft);
}

.wg-wf-rev-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-bottom: 6px;
}

.wg-wf-rev-tag {
  font-size: 11.5px;
  font-weight: 600;
}

.wg-wf-rev-tag.ins {
  color: var(--wf-green);
}

.wg-wf-rev-tag.del {
  color: var(--wf-red);
}

.wg-wf-rev-tag.local {
  color: var(--wf-blue);
}

.wg-wf-rev-btn {
  font-size: 11px;
  font-weight: 600;
  padding: 2px 8px;
  border-radius: 5px;
  border: 1px solid var(--wg-border-strong);
  background: var(--wg-card-bg);
  color: var(--wg-text);
  white-space: nowrap;
  transition: background-color 200ms ease, color 200ms ease, border-color 200ms ease;
}

.wg-wf-rev-btn.done {
  border-color: var(--wf-green);
  background: var(--wf-green);
  color: #ffffff;
}

:global(.dark) .wg-wf-rev-btn.done {
  color: #09090b;
}

.wg-wf-rev-quote {
  margin: 0 !important;
  font-size: 12.5px;
  line-height: 1.5;
  color: var(--wg-text);
}

.wg-wf-rev-quote.ins {
  text-decoration: underline;
  text-decoration-color: var(--wf-green);
  text-underline-offset: 3px;
}

.wg-wf-rev-quote.del {
  text-decoration: line-through;
  text-decoration-color: var(--wf-red);
  color: var(--vp-c-text-2);
}

:global(.dark) .wg-wf-rev-quote.del {
  color: #c4c4cc;
}

/* ---------- Demo 3: Multi-Doc Project Tree & Overview ---------- */
.wg-wf-tree {
  flex: 1;
  display: flex;
  flex-direction: column;
  gap: 5px;
  padding: 10px 12px;
}

.wg-wf-tree-meta {
  font-size: 11.5px;
  padding-bottom: 4px;
  border-bottom: 1px solid var(--wg-border);
  margin-bottom: 2px;
}

.wg-wf-tree-ok {
  color: var(--wf-green);
  font-weight: 500;
}

.wg-wf-tree-row {
  display: flex;
  align-items: center;
  gap: 7px;
  padding: 5px 8px;
  border-radius: 6px;
  border: 1px solid transparent;
  font-size: 12px;
  color: var(--wg-text);
  transition: background-color 180ms ease, border-color 180ms ease;
}

.wg-wf-tree-row.nested {
  padding-left: 18px;
}

.wg-wf-tree-row.active {
  background: var(--wf-blue-soft);
  border-color: var(--wf-blue);
  font-weight: 600;
}

.wg-wf-doc-ic {
  width: 15px;
  height: 15px;
  border-radius: 3px;
  background: #2563eb;
  color: #ffffff;
  font-size: 9.5px;
  font-weight: 700;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}

.wg-wf-tree-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.wg-wf-tree-badge {
  font-size: 10.5px;
  font-weight: 600;
  padding: 1px 6px;
  border-radius: 4px;
  white-space: nowrap;
}

.wg-wf-tree-badge.clean {
  color: var(--wf-green);
  background: var(--wf-green-soft);
}

.wg-wf-tree-badge.dirty {
  color: var(--wf-amber);
  background: var(--wf-amber-soft);
}

.wg-wf-tree-badge.staged {
  color: var(--wf-blue);
  background: var(--wf-blue-soft);
}

.wg-wf-tree-badge.untracked {
  color: var(--wg-muted);
  border: 1px solid var(--wg-border);
}

.wg-wf-open-tabs {
  display: flex;
  align-items: center;
  gap: 6px;
  overflow: hidden;
}

.wg-wf-tab-chip {
  font-size: 11px;
  padding: 2px 8px;
  border-radius: 4px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-muted);
  white-space: nowrap;
}

.wg-wf-tab-chip.current {
  border-color: var(--wf-blue);
  color: var(--wg-text);
  font-weight: 600;
}

.wg-wf-stat-row {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.wg-wf-stat-box {
  padding: 7px 10px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.wg-wf-stat-k {
  font-size: 11px;
  color: var(--wg-muted);
}

.wg-wf-stat-v {
  font-size: 13.5px;
  font-weight: 600;
  color: var(--wg-text);
}

.wg-wf-stat-v.mono {
  font-family: var(--vp-font-family-mono);
}

.wg-wf-stat-v.ok {
  color: var(--wf-green);
}

.wg-wf-change-list {
  display: flex;
  flex-direction: column;
  gap: 7px;
}

.wg-wf-change-row {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  padding: 7px 9px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  opacity: 0.36;
  transition: opacity 260ms ease, border-color 220ms ease, background-color 220ms ease;
}

.wg-wf-change-row.visible {
  opacity: 1;
}

.wg-wf-change-row.done {
  border-color: var(--wf-green-soft);
  background: var(--wf-green-soft);
}

/* ---------- Demo 4: Sync Ribbon Buttons ---------- */
.wg-wf-sync-bar {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
}

.wg-wf-sync-btn {
  text-align: center;
  padding: 6px 8px;
  border-radius: 6px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-subtle);
  color: var(--wg-muted);
  font-size: 12px;
  font-weight: 600;
  transition: border-color 200ms ease, background-color 200ms ease, color 200ms ease;
}

.wg-wf-sync-btn.active {
  border-color: var(--wf-blue);
  background: var(--wf-blue-soft);
  color: var(--wf-blue);
}

.wg-wf-sync-btn.done {
  border-color: var(--wf-green-soft);
  background: var(--wf-green-soft);
  color: var(--wf-green);
}

/* ---------- Footer ---------- */
.wg-wf-foot {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 16px;
  padding: 10px 16px;
  border-top: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  font-size: 12.5px;
  color: var(--wg-muted);
}

.wg-wf-foot a {
  color: var(--wg-text);
  font-weight: 600;
  text-decoration: none;
  white-space: nowrap;
}

.wg-wf-foot a:hover {
  text-decoration: underline;
  text-underline-offset: 3px;
}
</style>
