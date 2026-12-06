<script setup lang="ts">
import { ref, computed } from 'vue'
import { useLocale } from '../i18n'

interface RibbonBtn {
  id: string
  icon: string
  label: string
  size: 'large' | 'normal'
  tip: string
  scenario: string
  docLink: string
  docLabel: string
}

interface RibbonGroup {
  id: string
  label: string
  buttons: RibbonBtn[]
}

const groupsZh: RibbonGroup[] = [
  {
    id: 'versions',
    label: '提交与审阅',
    buttons: [
      {
        id: 'commit',
        icon: 'commit',
        label: '提交\n版本',
        size: 'large',
        tip: '保存当前文档并创建本地提交（快捷键 Ctrl/⌘ + Enter）。',
        scenario: '写完一节正文、调整完实验图表或准备发给导师审阅前，随时存下一个带说明的里程碑快照。支持离线语义摘要与 AI 自动写说明。',
        docLink: '/guide/commits-and-history',
        docLabel: '版本提交与历史回溯',
      },
      {
        id: 'graph',
        icon: 'graph',
        label: '提交图',
        size: 'large',
        tip: '在右侧查看批注、修订、分支和提交记录，预览或对比历史版本。',
        scenario: '展开右侧「批注、修订与提交」主窗格：上半区集中跳转并接受/拒绝全篇修订，下半区可视化浏览提交树与远程同步状态。',
        docLink: '/guide/commits-and-history#review-pane',
        docLabel: '右侧提交图窗格指南',
      },
      {
        id: 'review',
        icon: 'review',
        label: '返稿\n合并',
        size: 'large',
        tip: '选择送审版本和返稿文件，生成修订合并稿，可保留原始返稿为独立分支。',
        scenario: '发出初稿后自己本地又改了几版，收到导师/审稿人发回的带批注修改稿时，一键以当初送审版本为基准合并双方改动。',
        docLink: '/guide/return-merge',
        docLabel: '导师返稿审阅合并',
      },
      {
        id: 'compare',
        icon: 'compare',
        label: '对比\n版本',
        size: 'large',
        tip: '选一版与当前稿对比，或按 Ctrl/⌘ 多选两版对比。',
        scenario: '调用 Word / WPS 原生比较引擎，高亮呈现任意历史版本与当前稿（或任意两版之间）的文字、表格与格式差异。',
        docLink: '/guide/commits-and-history#compare',
        docLabel: '双版本差异对比',
      },
    ],
  },
  {
    id: 'branches',
    label: '分支',
    buttons: [
      {
        id: 'branch-new',
        icon: 'branch-new',
        label: '新建\n分支',
        size: 'large',
        tip: '选择任意起始历史版本并输入新分支名称。',
        scenario: '在不影响主稿 main 的前提下，开辟独立分支尝试大幅改写章节结构、准备期刊精简版或答辩专版。',
        docLink: '/guide/branches',
        docLabel: '新建分支指南',
      },
      {
        id: 'branch-switch',
        icon: 'branch-switch',
        label: '切换分支',
        size: 'normal',
        tip: '将当前稿安全切换到另一个本地分支的版本。',
        scenario: '在不同写作路线间原子切换原稿（有未提交改动时会贴心提醒先提交，崩溃可由 journal 自动恢复）。',
        docLink: '/guide/branches',
        docLabel: '切换分支说明',
      },
      {
        id: 'merge',
        icon: 'merge',
        label: '合并分支',
        size: 'normal',
        tip: '将所选分支合入当前分支，先生成修订审阅稿逐条确认。',
        scenario: '支线改写成熟后，自动寻找共同祖先生成修订审阅稿，逐条确认后建立规范的双父提交合并节点。',
        docLink: '/guide/branches',
        docLabel: '分支合并流程',
      },
      {
        id: 'branch-delete',
        icon: 'branch-delete',
        label: '删除分支',
        size: 'normal',
        tip: '删除已经合入当前分支的其他本地分支。',
        scenario: '清理已合并完成的临时分支；为保护成果，未合入当前分支的独立修改会被禁止误删。',
        docLink: '/guide/branches',
        docLabel: '分支安全清理',
      },
    ],
  },
  {
    id: 'retrieve',
    label: '历史旧版',
    buttons: [
      {
        id: 'preview',
        icon: 'preview',
        label: '预览版本',
        size: 'normal',
        tip: '选一个历史版本，在会话目录以只读模式打开。',
        scenario: '快速查阅某次旧版怎么写的、复制早期删掉的段落或公式，完全不触碰当前正在编辑的原稿。',
        docLink: '/guide/commits-and-history#retrieve',
        docLabel: '只读预览旧版',
      },
      {
        id: 'export',
        icon: 'export',
        label: '另存旧版',
        size: 'normal',
        tip: '将所选历史版本完整校验后另存为新的 DOCX 文档。',
        scenario: '需要把某个里程碑版本单独导出发给别人存档时使用，流式校验写出，绝不留下半截损坏文件。',
        docLink: '/guide/commits-and-history#retrieve',
        docLabel: '另存导出旧版',
      },
      {
        id: 'restore',
        icon: 'restore',
        label: '恢复旧版',
        size: 'normal',
        tip: '先保存归档当前稿，再将所选旧版恢复回原文件并记录新提交。',
        scenario: '想彻底回退到某个早期版本重新出发：先自动保存当前进展，再原子回滚并追加新提交，新旧历史均不丢失。',
        docLink: '/guide/commits-and-history#retrieve',
        docLabel: '安全恢复旧版',
      },
    ],
  },
  {
    id: 'workspace',
    label: '项目管理',
    buttons: [
      {
        id: 'workspace',
        icon: 'workspace',
        label: '项目\n侧栏',
        size: 'large',
        tip: '在编辑器左侧浏览项目目录、Git 状态徽标和已打开文档标签。',
        scenario: '左侧展开文件树浏览器与多文档标签栏，实时看到每份 .docx 的修改/同步状态，单击展开子目录、双击秒切稿件。',
        docLink: '/guide/workspace-and-projects',
        docLabel: '左侧项目侧栏',
      },
      {
        id: 'project',
        icon: 'project',
        label: '项目\n概览',
        size: 'large',
        tip: '将文件夹设为多文档项目，或集中查看全部稿件状态并一键获取/推送。',
        scenario: '把整套论文/标书目录设为项目：多份稿件共用去重仓库与同一个远程仓库，一屏总览各章进度并批量同步。',
        docLink: '/guide/workspace-and-projects',
        docLabel: '多文档项目概览',
      },
    ],
  },
  {
    id: 'remote',
    label: '远程协作',
    buttons: [
      {
        id: 'pull',
        icon: 'pull',
        label: '拉取',
        size: 'large',
        tip: '获取远程更新并合入当前稿；双方有独立修改时自动生成修订合并稿。',
        scenario: '日常协作核心入口：远端领先时自动快进更新；双方同时改了同一份稿件时自动进入可视化修订审阅合并。',
        docLink: '/guide/collaboration',
        docLabel: '拉取与分歧合并',
      },
      {
        id: 'push',
        icon: 'push',
        label: '推送',
        size: 'large',
        tip: '将当前分支已提交的版本非强制推送到远程仓库。',
        scenario: '把本地已提交的阶段成果上传到 GitHub、Gitee 或内网 GitLab / Gitea，异地备份或供合作者拉取。',
        docLink: '/guide/collaboration',
        docLabel: '安全推送说明',
      },
      {
        id: 'fetch',
        icon: 'fetch',
        label: '获取',
        size: 'normal',
        tip: '仅下载远程最新提交和分支状态，不改动当前正文。',
        scenario: '想先看看合作者有没有推新版本、领先或落后几条提交，但暂时不想改动手头正在写的文档时使用。',
        docLink: '/guide/collaboration',
        docLabel: '仅获取远端状态',
      },
      {
        id: 'link',
        icon: 'link',
        label: '关联仓库',
        size: 'normal',
        tip: '为当前稿件或所在项目关联 GitHub、Gitee 或自建 Git 仓库。',
        scenario: '支持 HTTPS、SSH（含自定义端口）与内网自建服务器多级子组地址，认证直接复用系统 Git 凭据管理器或 SSH 密钥。',
        docLink: '/guide/collaboration',
        docLabel: '关联远程仓库',
      },
      {
        id: 'clone',
        icon: 'clone',
        label: '克隆仓库',
        size: 'normal',
        tip: '将远程 WordGit 项目或单份稿件完整克隆还原到本地文件夹。',
        scenario: '换新电脑或课题组成员加入协作时，输入仓库地址即可把整套目录结构与全部版本历史一键拉回本地。',
        docLink: '/guide/collaboration',
        docLabel: '克隆协作仓库',
      },
    ],
  },
  {
    id: 'info',
    label: '设置与关于',
    buttons: [
      {
        id: 'about',
        icon: 'about',
        label: 'WordGit\n0.14.0',
        size: 'large',
        tip: '查看版本、检查正式/Beta 更新、导出脱敏诊断包、安装/修复 Git。',
        scenario: '打开关于与维护中心：在线检查版本更新、一键导出自动脱敏的诊断包或复制诊断信息、打开日志目录或离线安装修复 Git。',
        docLink: '/reference/troubleshooting',
        docLabel: '诊断与版本更新',
      },
      {
        id: 'settings',
        icon: 'settings',
        label: '设置',
        size: 'large',
        tip: '界面语言、提交署名、AI 摘要、数据目录、更新渠道与诊断包，Word 与 WPS 共用一份设置。',
        scenario: '首次使用时设置界面语言与提交署名；配置 AI 摘要（API Key 由内核加密保存）；C 盘空间紧张时在「存储与迁移」中把历史仓库迁到大容量分区；在「更新与诊断」中开启 Beta 提醒或导出诊断包。',
        docLink: '/reference/ribbon',
        docLabel: '设置窗口说明',
      },
    ],
  },
]

type ButtonText = Pick<RibbonBtn, 'label' | 'tip' | 'scenario' | 'docLabel'>

// English copy, keyed by group / button id. Structure, icons and links come from groupsZh.
const groupLabelsEn: Record<string, string> = {
  versions: 'Commit & Review',
  branches: 'Branches',
  retrieve: 'Past Versions',
  workspace: 'Project',
  remote: 'Collaboration',
  info: 'Settings & About',
}

const buttonsEn: Record<string, ButtonText> = {
  commit: {
    label: 'Commit',
    tip: 'Save the current document and create a local commit (shortcut Ctrl/⌘ + Enter).',
    scenario:
      'After finishing a section, reworking figures or before sending a draft to your advisor, save a milestone snapshot with a message. Supports offline semantic summaries and AI-written messages.',
    docLabel: 'Commits & History',
  },
  graph: {
    label: 'Commit\nGraph',
    tip: 'View comments, tracked changes, branches and commits on the right; preview or compare older versions.',
    scenario:
      'Opens the "Comments, Revisions & Commits" pane: the top half lets you jump through and accept or reject every tracked change, the bottom half visualizes the commit tree and remote sync status.',
    docLabel: 'Commit graph pane guide',
  },
  review: {
    label: 'Merge\nReturned',
    tip: 'Pick the version you sent for review and the returned file to build a merged draft with tracked changes; optionally keep the returned file as its own branch.',
    scenario:
      'You kept editing locally after sending a draft, and now your advisor or reviewer sends back a marked-up copy: merge both sides in one step, using the version you sent as the common base.',
    docLabel: 'Merging advisor feedback',
  },
  compare: {
    label: 'Compare\nVersions',
    tip: 'Compare one version with the current draft, or hold Ctrl/⌘ to pick two versions.',
    scenario:
      'Uses the native Word / WPS compare engine to highlight text, table and formatting differences between any older version and the current draft, or between any two versions.',
    docLabel: 'Comparing two versions',
  },
  'branch-new': {
    label: 'New\nBranch',
    tip: 'Pick any starting version from history and enter a new branch name.',
    scenario:
      'Try a major restructuring, a shorter journal edition or a defense version on its own branch without touching the main draft.',
    docLabel: 'Creating branches',
  },
  'branch-switch': {
    label: 'Switch Branch',
    tip: 'Safely switch the current document to the version on another local branch.',
    scenario:
      'Atomically swaps the document between writing routes (you are reminded to commit pending changes first, and a journal restores state after a crash).',
    docLabel: 'Switching branches',
  },
  merge: {
    label: 'Merge Branch',
    tip: 'Merge the selected branch into the current one, reviewing a tracked-changes draft first.',
    scenario:
      'When an alternate draft is ready, WordGit finds the common ancestor, builds a tracked-changes review draft and, once you have confirmed each change, records a proper two-parent merge commit.',
    docLabel: 'Branch merge workflow',
  },
  'branch-delete': {
    label: 'Delete Branch',
    tip: 'Delete other local branches that are already merged into the current branch.',
    scenario:
      'Clean up finished temporary branches; branches with work not yet merged into the current branch are protected from accidental deletion.',
    docLabel: 'Cleaning up branches safely',
  },
  preview: {
    label: 'Preview Version',
    tip: 'Pick an older version and open it read-only from a session folder.',
    scenario:
      'Check how an earlier draft read, or copy back a paragraph or formula you deleted, without touching the document you are editing.',
    docLabel: 'Read-only preview',
  },
  export: {
    label: 'Save Old Version As',
    tip: 'Verify the selected version in full and save it as a new DOCX file.',
    scenario:
      'Export a milestone version on its own to send or archive. Output is streamed and verified, so a half-written, corrupted file is never left behind.',
    docLabel: 'Exporting an old version',
  },
  restore: {
    label: 'Restore Old Version',
    tip: 'Archive the current draft first, then restore the selected version into the original file and record a new commit.',
    scenario:
      'Start over from an earlier version: your current progress is saved first, then the rollback is applied atomically as a new commit, so no history is lost.',
    docLabel: 'Restoring safely',
  },
  workspace: {
    label: 'Project\nSidebar',
    tip: 'Browse the project folder, Git status badges and open-document tabs on the left of the editor.',
    scenario:
      'A folder tree and document tabs on the left show the change and sync state of every .docx in real time; click to expand a folder, double-click to switch drafts.',
    docLabel: 'Project sidebar',
  },
  project: {
    label: 'Project\nOverview',
    tip: 'Turn a folder into a multi-document project, or see every document’s status and fetch / push them all at once.',
    scenario:
      'Make a whole thesis or proposal folder a project: all documents share one deduplicated repository and one remote, with a single-screen overview of each chapter and batch sync.',
    docLabel: 'Multi-document project overview',
  },
  pull: {
    label: 'Pull',
    tip: 'Fetch remote updates and merge them into the current draft; divergent edits produce a merged tracked-changes draft automatically.',
    scenario:
      'The everyday collaboration entry point: fast-forwards when the remote is ahead, and opens a visual tracked-changes merge when both sides edited the same document.',
    docLabel: 'Pulling & resolving divergence',
  },
  push: {
    label: 'Push',
    tip: 'Push committed versions on the current branch to the remote (never forced).',
    scenario:
      'Upload committed milestones to GitHub, Gitee or an intranet GitLab / Gitea for off-site backup or for collaborators to pull.',
    docLabel: 'Pushing safely',
  },
  fetch: {
    label: 'Fetch',
    tip: 'Download only the latest remote commits and branch status, without changing the document text.',
    scenario:
      'See whether collaborators pushed new versions and how many commits you are ahead or behind, without touching the document you are writing.',
    docLabel: 'Fetching remote status',
  },
  link: {
    label: 'Link Repository',
    tip: 'Link the current document, or its whole project, to a GitHub, Gitee or self-hosted Git repository.',
    scenario:
      'Supports HTTPS, SSH (including custom ports) and multi-level subgroup URLs on self-hosted servers; authentication reuses the system Git credential manager or your SSH keys.',
    docLabel: 'Linking a remote repository',
  },
  clone: {
    label: 'Clone Repository',
    tip: 'Clone a remote WordGit project or single document into a local folder.',
    scenario:
      'On a new computer, or when a group member joins, enter the repository URL to bring back the full folder structure and every version in one step.',
    docLabel: 'Cloning a shared repository',
  },
  about: {
    label: 'WordGit\n0.14.0',
    tip: 'See the version, check stable / Beta updates, export a redacted diagnostics package and install or repair Git.',
    scenario:
      'Opens the about & maintenance center: check for updates online, export an automatically redacted diagnostics package or copy diagnostics, open the log folder or install / repair Git offline.',
    docLabel: 'Diagnostics & updates',
  },
  settings: {
    label: 'Settings',
    tip: 'Interface language, commit author, AI summary, data folder, update channel and diagnostics — one set of settings shared by Word and WPS.',
    scenario:
      'Pick the interface language and commit author on first use; set up the AI summary (the API key is encrypted by the kernel); move the history to a larger drive under Storage when drive C runs low; turn on Beta notices or export diagnostics under Updates & Diagnostics.',
    docLabel: 'The Settings window',
  },
}

const { isEn, link } = useLocale()

const groups = computed<RibbonGroup[]>(() =>
  isEn.value
    ? groupsZh.map((g) => ({
        ...g,
        label: groupLabelsEn[g.id] ?? g.label,
        buttons: g.buttons.map((b) => ({ ...b, ...(buttonsEn[b.id] ?? {}) })),
      }))
    : groupsZh
)

const ui = computed(() =>
  isEn.value
    ? { aria: 'Interactive tour of the WordGit ribbon', large: 'Primary button', normal: 'Compact button' }
    : { aria: 'WordGit 顶部功能区交互导览', large: '高频主按钮', normal: '紧凑行按钮' }
)

const props = withDefaults(
  defineProps<{
    compact?: boolean
  }>(),
  {
    compact: false,
  }
)

const selectedId = ref('commit')

const allButtons = computed(() => groups.value.flatMap((g) => g.buttons.map((b) => ({ ...b, groupLabel: g.label }))))
const activeButton = computed(() => allButtons.value.find((b) => b.id === selectedId.value) ?? allButtons.value[0])

function layoutColumns(buttons: RibbonBtn[]) {
  const cols: { type: 'large' | 'stack'; items: RibbonBtn[] }[] = []
  let i = 0
  while (i < buttons.length) {
    if (buttons[i].size === 'large') {
      cols.push({ type: 'large', items: [buttons[i]] })
      i++
    } else {
      const stack: RibbonBtn[] = []
      while (i < buttons.length && buttons[i].size === 'normal' && stack.length < 3) {
        stack.push(buttons[i])
        i++
      }
      cols.push({ type: 'stack', items: stack })
    }
  }
  return cols
}
</script>

<template>
  <div class="wg-rb-wrap">
    <!-- Simulated Office Ribbon Strip -->
    <div class="wg-rb-strip" role="region" :aria-label="ui.aria">
      <div class="wg-rb-scroll">
        <div v-for="group in groups" :key="group.id" class="wg-rb-group">
          <div class="wg-rb-cols">
            <template v-for="(col, cIdx) in layoutColumns(group.buttons)" :key="cIdx">
              <!-- Large Button -->
              <button
                v-if="col.type === 'large'"
                type="button"
                class="wg-rb-btn large"
                :class="{ active: selectedId === col.items[0].id }"
                @click="selectedId = col.items[0].id"
              >
                <span class="wg-rb-icon large">
                  <svg v-if="col.items[0].icon === 'commit'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round"><circle cx="16" cy="16" r="5"/><path d="M3 16h8M21 16h8"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'graph'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round"><path d="M10 10v12M10 12c0 5.5 12 3.5 12 7"/><circle cx="10" cy="7" r="3"/><circle cx="10" cy="25" r="3"/><circle cx="22" cy="22" r="3"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'review'" viewBox="0 0 32 32"><g fill="none" stroke="#f59e0b" stroke-width="2.2" stroke-linejoin="round" stroke-linecap="round"><path d="M6 3h13l6 6v12"/><path d="M19 3v6h6"/><path d="M6 3v26h11"/><path d="M10 13h9M10 18h6"/><path d="M19 27l3 2 6-8"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'compare'" viewBox="0 0 32 32"><g fill="none" stroke="#f59e0b" stroke-width="2.2" stroke-linejoin="round" stroke-linecap="round"><path d="M3 6h11v22H3zM18 6h11v22H18z"/><path d="M6 12h5M6 17h5M21 12h5M21 17h5M21 22h3"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'branch-new'" viewBox="0 0 32 32"><g fill="none" stroke="#22c55e" stroke-width="2.2" stroke-linecap="round"><path d="M9 10v17M9 12c0 5 10 3.5 10 7"/><circle cx="9" cy="7" r="3"/><circle cx="19" cy="22" r="3"/><path d="M25 5v8M21 9h8"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'workspace'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><rect x="4" y="5" width="24" height="22" rx="2.5"/><path d="M13 5v22M7.5 11h2.5M7.5 16h2.5M7.5 21h2.5"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'project'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 9a2 2 0 0 1 2-2h6l3 3h11a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/><path d="M11 16h10M11 21h6"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'pull'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 4v18M9 15l7 7 7-7M6 28h20"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'push'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 28V10M9 17l7-7 7 7M6 4h20"/></g></svg>
                  <svg v-else-if="col.items[0].icon === 'about'" viewBox="0 0 32 32"><rect x="8" y="3" width="22" height="26" rx="4.5" fill="#1f63ba"/><path d="M12.5 3h13A4.5 4.5 0 0 1 30 7.5V10H8V7.5A4.5 4.5 0 0 1 12.5 3z" fill="#5cb8f6"/><path d="M8 9.5h22v6.7H8z" fill="#2f84dc"/><path d="M8 22.5h22v2A4.5 4.5 0 0 1 25.5 29h-13A4.5 4.5 0 0 1 8 24.5z" fill="#164790"/><g fill="none" stroke="#fff" stroke-width="2.3" stroke-linecap="round"><path d="M19 8.5v15"/><path d="M19 19c0-3 6-2 6-5.8"/></g><circle cx="19" cy="8.5" r="2.7" fill="#fff"/><circle cx="19" cy="8.5" r="1.15" fill="#5cb8f6"/><circle cx="19" cy="23.5" r="2.7" fill="#fff"/><circle cx="19" cy="23.5" r="1.15" fill="#164790"/><circle cx="25" cy="12.5" r="2.5" fill="#fff"/><circle cx="25" cy="12.5" r="1.05" fill="#2f84dc"/><rect x="2" y="9.5" width="12.5" height="13" rx="2.5" fill="#2573c9" stroke="#62b2f5" stroke-width="0.6"/><path d="M4.5 12.8l1.55 6.4h1.3l0.9-4 0.9 4h1.3l1.55-6.4H10.7l-0.9 4.2-0.9-4.2H7.6l-0.9 4.2-0.9-4.2z" fill="#fff"/></svg>
                  <svg v-else-if="col.items[0].icon === 'settings'" viewBox="0 0 32 32"><g fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M13.6 4h4.8l.8 3.4 2.6 1.5 3.3-1 2.4 4.2-2.5 2.4v3l2.5 2.4-2.4 4.2-3.3-1-2.6 1.5-.8 3.4h-4.8l-.8-3.4-2.6-1.5-3.3 1-2.4-4.2 2.5-2.4v-3L4.5 12.1l2.4-4.2 3.3 1 2.6-1.5z"/><circle cx="16" cy="16" r="4"/></g></svg>
                </span>
                <span class="wg-rb-caption">{{ col.items[0].label }}</span>
              </button>

              <!-- 3-Row Stacked Normal Buttons -->
              <div v-else class="wg-rb-stack">
                <button
                  v-for="item in col.items"
                  :key="item.id"
                  type="button"
                  class="wg-rb-btn normal"
                  :class="{ active: selectedId === item.id }"
                  @click="selectedId = item.id"
                >
                  <span class="wg-rb-icon normal">
                    <svg v-if="item.icon === 'branch-switch'" viewBox="0 0 32 32"><g fill="none" stroke="#22c55e" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M5 11h20l-5-5M27 21H7l5 5"/></g></svg>
                    <svg v-else-if="item.icon === 'merge'" viewBox="0 0 32 32"><g fill="none" stroke="#22c55e" stroke-width="2.6" stroke-linecap="round"><path d="M10 5v17M22 10c0 8-12 6.5-12 12"/><circle cx="10" cy="25" r="3"/><circle cx="22" cy="7" r="3"/></g></svg>
                    <svg v-else-if="item.icon === 'branch-delete'" viewBox="0 0 32 32"><g fill="none" stroke="#ef4444" stroke-width="2.6" stroke-linecap="round"><path d="M9 10v17M9 12c0 5 10 3.5 10 7"/><circle cx="9" cy="7" r="3"/><circle cx="19" cy="22" r="3"/><path d="M22 6l6 6M28 6l-6 6"/></g></svg>
                    <svg v-else-if="item.icon === 'preview'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.6" stroke-linejoin="round"><path d="M7 3h13l6 6v20H7z"/><path d="M20 3v6h6"/><circle cx="16" cy="19" r="3.8"/></g></svg>
                    <svg v-else-if="item.icon === 'export'" viewBox="0 0 32 32"><g fill="none" stroke="currentColor" stroke-width="2.6" stroke-linejoin="round" stroke-linecap="round"><path d="M6 3h13l6 6v20H6z"/><path d="M19 3v6h6"/><path d="M15 13v10M11 19l4 4 4-4"/></g></svg>
                    <svg v-else-if="item.icon === 'restore'" viewBox="0 0 32 32"><g fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M5 16a11 11 0 1 0 4-8.5"/><path d="M5 5v6h6"/><path d="M16 10v7l4 3"/></g></svg>
                    <svg v-else-if="item.icon === 'fetch'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M27 16a11 11 0 1 1-4-8.5"/><path d="M27 5v6h-6"/></g></svg>
                    <svg v-else-if="item.icon === 'link'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.6" stroke-linecap="round"><path d="M14 18a6 6 0 0 0 8 0l4-4a6 6 0 0 0-8-8l-2 2"/><path d="M18 14a6 6 0 0 0-8 0l-4 4a6 6 0 0 0 8 8l2-2"/></g></svg>
                    <svg v-else-if="item.icon === 'clone'" viewBox="0 0 32 32"><g fill="none" stroke="#3b82f6" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M9 21a6 6 0 0 1 1-12 8 8 0 0 1 15 2 5 5 0 0 1-1 10"/><path d="M16 14v14M12 24l4 4 4-4"/></g></svg>
                  </span>
                  <span class="wg-rb-row-label">{{ item.label }}</span>
                </button>
              </div>
            </template>
          </div>
          <div class="wg-rb-group-label">{{ group.label }}</div>
        </div>
      </div>
    </div>

    <!-- Active Button Detail Inspector -->
    <div class="wg-rb-inspector">
      <div class="wg-rb-info-head">
        <div class="wg-rb-info-title">
          <strong>{{ activeButton.label.replace('\n', isEn ? ' ' : '') }}</strong>
          <span class="wg-rb-pill">{{ activeButton.groupLabel }}</span>
          <span class="wg-rb-pill muted">
            {{ activeButton.size === 'large' ? ui.large : ui.normal }}
          </span>
        </div>
        <a class="wg-rb-jump" :href="link(activeButton.docLink)">
          {{ activeButton.docLabel }} →
        </a>
      </div>
      <div class="wg-rb-tip">{{ activeButton.tip }}</div>
      <p v-if="!props.compact" class="wg-rb-scenario">{{ activeButton.scenario }}</p>
    </div>
  </div>
</template>

<style scoped>
.wg-rb-wrap {
  display: flex;
  flex-direction: column;
  gap: 12px;
  margin: 14px 0 20px;
}

.wg-rb-strip {
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-bg);
  overflow: hidden;
}

.wg-rb-scroll {
  display: flex;
  align-items: stretch;
  overflow-x: auto;
  -webkit-overflow-scrolling: touch;
  padding: 12px 10px 8px;
  gap: 0;
}

.wg-rb-group {
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  padding: 0 10px;
  border-right: 1px solid var(--wg-border);
  flex-shrink: 0;
}

.wg-rb-group:last-child {
  border-right: 0;
}

.wg-rb-cols {
  display: flex;
  align-items: flex-start;
  gap: 4px;
  min-height: 82px;
}

.wg-rb-btn {
  border: 1px solid transparent;
  border-radius: 6px;
  background: transparent;
  color: var(--wg-text);
  cursor: pointer;
  transition: background-color 130ms ease, border-color 130ms ease;
}

.wg-rb-btn:hover {
  background: var(--vp-c-bg-soft);
  border-color: var(--wg-border);
}

.wg-rb-btn.active {
  background: var(--vp-c-bg-soft);
  border-color: var(--wg-text);
}

.wg-rb-btn.large {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: flex-start;
  gap: 5px;
  padding: 6px 8px 5px;
  min-width: 52px;
  height: 80px;
}

.wg-rb-icon.large {
  width: 30px;
  height: 30px;
  display: inline-flex;
  color: var(--wg-muted);
}

.wg-rb-icon.large svg,
.wg-rb-icon.normal svg {
  width: 100%;
  height: 100%;
}

.wg-rb-caption {
  font-size: 11.5px;
  line-height: 1.28;
  font-weight: 500;
  white-space: pre-line;
  text-align: center;
}

.wg-rb-stack {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.wg-rb-btn.normal {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 3px 8px 3px 6px;
  height: 25px;
  white-space: nowrap;
}

.wg-rb-icon.normal {
  width: 16px;
  height: 16px;
  display: inline-flex;
  flex-shrink: 0;
  color: var(--wg-muted);
}

.wg-rb-row-label {
  font-size: 12px;
  font-weight: 500;
  line-height: 1;
}

.wg-rb-group-label {
  margin-top: 6px;
  padding-top: 4px;
  text-align: center;
  font-size: 11px;
  color: var(--wg-muted);
  white-space: nowrap;
}

.wg-rb-inspector {
  padding: 15px 18px;
  border: 1px solid var(--wg-border);
  border-radius: 10px;
  background: var(--wg-card-subtle);
}

.wg-rb-info-head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 14px;
  margin-bottom: 6px;
}

.wg-rb-info-title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  font-size: 15px;
  color: var(--wg-text);
}

.wg-rb-pill {
  font-size: 11.5px;
  font-weight: 500;
  padding: 1px 7px;
  border-radius: 999px;
  border: 1px solid var(--wg-border);
  background: var(--wg-card-bg);
  color: var(--wg-text);
}

.wg-rb-pill.muted {
  color: var(--wg-muted);
}

.wg-rb-jump {
  font-size: 13px;
  font-weight: 600 !important;
  color: var(--wg-text) !important;
  text-decoration: none !important;
}

.wg-rb-jump:hover {
  text-decoration: underline !important;
}

.wg-rb-tip {
  font-size: 13px;
  font-weight: 500;
  color: var(--wg-text);
  margin-bottom: 4px;
}

.wg-rb-scenario {
  margin: 0 !important;
  font-size: 13px;
  line-height: 1.68 !important;
  color: var(--vp-c-text-2);
}
</style>
