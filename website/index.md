---
layout: home

hero:
  name: WordGit
  text: 把 Git 真正带进 Word 与 WPS
  tagline: 告别「论文_最终版_定稿3_导师修改.docx」。无需敲一行命令行，直接在编辑器侧栏完成版本提交、离线/AI 自动摘要、导师返稿三方合并与多文档项目协作。
  actions:
    - theme: brand
      text: 下载与安装
      link: /guide/installation
    - theme: alt
      text: 5 分钟快速上手
      link: /guide/quick-start
    - theme: alt
      text: 实战场景指南
      link: /guide/best-practices

features:
  - title: 提交图与任意版本回溯
    details: 右侧窗格可视化追踪分支与提交树，随时只读预览历史稿、原生高亮对比两版差异或安全原地回滚。
    link: /guide/commits-and-history
    linkText: 版本管理指南
  - title: 语义差异与 AI 自动摘要
    details: 离线即可解析章节、段落、表格与批注增删生成中文摘要；也可一键接入 DeepSeek、千问、GLM 或本地 Ollama。
    link: /guide/ai-commit-assistant
    linkText: AI 摘要配置
  - title: 导师返稿三方修订合并
    details: 发给导师审阅后本地继续改也不怕分叉——以当初送审提交为基准生成原生修订合并稿，侧栏逐条确认并归档原始返稿。
    link: /guide/return-merge
    linkText: 返稿合并流程
  - title: 项目侧栏与多文档仓库
    details: 整套论文或标书目录共用一个去重历史库与远程仓库，各份稿件独立分支，左侧目录树与标签栏秒切文档。
    link: /guide/workspace-and-projects
    linkText: 多文档项目
  - title: 跨平台与自建 Git 协作
    details: 支持 HTTPS / SSH 连接 GitHub、Gitee 及内网自建 Gitea / GitLab，Windows、Linux、macOS 仓库无缝互通。
    link: /guide/collaboration
    linkText: 远程协作指南
  - title: Rust 内核与双重安全保护
    details: 内容分块去重省空间，fsync 断电落盘 + 两段式原子替换与崩溃意图日志自动恢复，全方位守护原稿安全。
    link: /reference/storage-and-backup
    linkText: 存储与安全机制
---

<section class="wg-home-section">
  <div class="wg-stats-grid">
    <div class="wg-stat-card">
      <div class="wg-stat-val">0 命令行门槛</div>
      <div class="wg-stat-desc">免管理员权限，未装 Git 时自动从国内镜像静默配置隔离版 MinGit</div>
    </div>
    <div class="wg-stat-card">
      <div class="wg-stat-val">6 组 20 项功能区</div>
      <div class="wg-stat-desc">Word 与 WPS 统一专属矢量图标与高低频分层布局，自动适配深浅色皮肤</div>
    </div>
    <div class="wg-stat-card">
      <div class="wg-stat-val">分块去重存储</div>
      <div class="wg-stat-desc">多版本与多文档间相同高清图片只存一份，后台空闲自动增量整理</div>
    </div>
    <div class="wg-stat-card">
      <div class="wg-stat-val">100% 本地可控</div>
      <div class="wg-stat-desc">历史存于本机磁盘，服务仅监听 127.0.0.1 鉴权，支持零联网摘要与本地模型</div>
    </div>
  </div>
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>为什么告别「复制副本改文件名」？</h2>
    <p>把软件工程验证成熟的 Git 版本控制，转化为符合科研与办公直觉的原生文档体验。</p>
  </div>
  <div class="wg-compare-grid">
    <div class="wg-compare-card muted">
      <div class="wg-compare-badge">传统手工副本方式</div>
      <ul class="wg-compare-list">
        <li>文件夹里堆满 <code>初稿_v2_改3_老师批注_最终定稿.docx</code>，分不清哪份最新</li>
        <li>隔两周想找回某段删掉的推导或旧表格，只能逐个打开十几个文件大海捞针</li>
        <li>发给导师审阅期间自己又改了第 3、4 章，收到导师返稿只能双屏肉眼逐行比对</li>
        <li>每复制一份带实验高清图的论文就多占几十 MB，微信/邮件互传极易互相覆盖</li>
      </ul>
    </div>
    <div class="wg-compare-card highlight">
      <div class="wg-compare-badge strong">使用 WordGit 工作流</div>
      <ul class="wg-compare-list">
        <li>始终只维护<strong>同一份主文档</strong>，所有阶段节点按清晰的提交树与分支归档</li>
        <li>每次提交带结构化改动摘要，选中任意历史节点一键<strong>只读预览</strong>或<strong>原生修订对比</strong></li>
        <li>指定当初的「送审版本」一键生成<strong>三方修订合并稿</strong>，侧栏逐条跳转接受/拒绝</li>
        <li>相同图片与样式跨版本去重，接入 GitHub / Gitee / 内网 Git 服务器安全拉取与推送</li>
      </ul>
    </div>
  </div>
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>顶部功能区交互导览</h2>
    <p>点击下方任意按钮，查看其设计定位、典型使用时机与对应手册章节。</p>
  </div>
  <RibbonShowcase />
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>三大高频实战场景</h2>
    <p>无论单人长文打磨、师生多轮改稿还是团队标书合写，都有清晰顺手的操作闭环。</p>
  </div>
  <div class="wg-workflow-grid">
    <div class="wg-workflow-card">
      <div class="wg-workflow-step">场景 01 · 个人深度写作</div>
      <h3>硕博学位论文与期刊投稿</h3>
      <ol>
        <li>每写完一节点击<strong>提交版本</strong>，用自动摘要记录章节与图表增删；</li>
        <li>大改结构或压缩篇幅投不同期刊前<strong>新建分支</strong>，主稿稳妥不受影响；</li>
        <li>随时按住 Ctrl 选任意两版执行<strong>对比版本</strong>，所有增删一目了然。</li>
      </ol>
      <a href="/WordGit/guide/best-practices#thesis">查看学位论文最佳实践 →</a>
    </div>
    <div class="wg-workflow-card">
      <div class="wg-workflow-step">场景 02 · 外部审稿回流</div>
      <h3>导师 / 合作者多轮返稿合并</h3>
      <ol>
        <li>将第 A 版发给导师审阅，等待期间继续在本地推进修改至第 B 版；</li>
        <li>收到导师带批注修订的返稿后打开<strong>返稿合并</strong>，选定送审基准 A；</li>
        <li>生成原生修订合并稿，在右侧窗格逐条确认，原始返稿自动留存为独立分支。</li>
      </ol>
      <a href="/WordGit/guide/return-merge">查看返稿合并详解 →</a>
    </div>
    <div class="wg-workflow-card">
      <div class="wg-workflow-step">场景 03 · 团队多稿协同</div>
      <h3>课题组多文档项目与内网协作</h3>
      <ol>
        <li>点击<strong>项目概览</strong>将目录设为项目，开题、各章正文与附表共用同一仓库；</li>
        <li>通过左侧<strong>项目侧栏</strong>直观查看各稿修改/同步徽标，双击秒切文档；</li>
        <li>关联 GitHub、Gitee 或内网自建 Gitea / GitLab，一键获取或推送整套项目。</li>
      </ol>
      <a href="/WordGit/guide/workspace-and-projects">查看多文档项目指南 →</a>
    </div>
  </div>
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>真实界面实拍</h2>
    <p>切换左侧模块查看嵌入编辑器后的真实运行截图，点击画面可全屏放大。</p>
  </div>
  <GalleryGrid />
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>从 GitHub Release 直接下载与安装</h2>
    <p>自动匹配当前系统，支持切换正式版、Beta 预览版与历史版本直接下载安装包。</p>
  </div>
  <ReleaseDownload compact />
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>在线手册全景目录</h2>
    <p>按主题快速检索 WordGit 的全部使用流程、命令行接口与排障参考。</p>
  </div>
  <div class="wg-toc-grid">
    <div class="wg-toc-col">
      <h3>入门与安装</h3>
      <ul>
        <li><a href="/WordGit/guide/what-is-wordgit">什么是 WordGit 与适用边界</a></li>
        <li><a href="/WordGit/guide/installation">下载与安装（GitHub Release 直装）</a></li>
        <li><a href="/WordGit/guide/quick-start">5 分钟快速上手与状态说明</a></li>
        <li><a href="/WordGit/guide/best-practices">四大实战场景最佳实践</a></li>
      </ul>
    </div>
    <div class="wg-toc-col">
      <h3>日常写作与审阅</h3>
      <ul>
        <li><a href="/WordGit/guide/commits-and-history">版本提交、右侧窗格与历史对比</a></li>
        <li><a href="/WordGit/guide/ai-commit-assistant">离线语义摘要与 AI 提交助手</a></li>
        <li><a href="/WordGit/guide/branches">本地分支创建、切换与合并</a></li>
        <li><a href="/WordGit/guide/return-merge">导师返稿与多轮审阅合并</a></li>
      </ul>
    </div>
    <div class="wg-toc-col">
      <h3>多文档与跨平台协作</h3>
      <ul>
        <li><a href="/WordGit/guide/workspace-and-projects">项目侧栏与多文档统一仓库</a></li>
        <li><a href="/WordGit/guide/collaboration">多人远程协作与自建 Git 服务</a></li>
        <li><a href="/WordGit/guide/wps-and-macos">WPS 文字专栏（Win / Linux / macOS）</a></li>
      </ul>
    </div>
    <div class="wg-toc-col">
      <h3>参考、CLI 与排障</h3>
      <ul>
        <li><a href="/WordGit/reference/ribbon">功能区 20 按钮全景速查</a></li>
        <li><a href="/WordGit/reference/cli">命令行（CLI）与环境变量</a></li>
        <li><a href="/WordGit/reference/storage-and-backup">数据位置、分块压缩与备份</a></li>
        <li><a href="/WordGit/reference/troubleshooting">一键诊断、错误码与常见问题</a></li>
        <li><a href="/WordGit/reference/changelog">版本更新日志（Changelog）</a></li>
        <li><a href="/WordGit/reference/architecture">系统架构与本地安全边界</a></li>
      </ul>
    </div>
  </div>

  <div class="wg-notice-strip">
    <strong>安全使用提示：</strong>您是自己文档项目的唯一负责人，关键里程碑修改前建议定期备份原稿与 <code>repositories</code> 数据目录；需要执行切换分支、原地恢复、拉取或完成合并等原地写回操作时，请将稿件放在 OneDrive / 坚果云等实时同步目录之外的本地磁盘路径。详见 <a href="/WordGit/reference/disclaimer">免责声明与开源许可</a>。
  </div>
</section>
