---
layout: home

hero:
  name: WordGit
  text: 把 Git 带进 Word 与 WPS
  tagline: 告别「论文_最终版_改2.docx」。直接在编辑器侧栏完成版本提交、AI 自动摘要、导师返稿合并与多文档协作。
  actions:
    - theme: brand
      text: 下载与安装
      link: /guide/installation
    - theme: alt
      text: 5 分钟快速上手
      link: /guide/quick-start

features:
  - title: 提交图与版本回溯
    details: 侧栏可视化追踪分支与提交，随时预览只读旧版、双版对比或安全原地恢复。
    link: /guide/commits-and-history
    linkText: 版本管理指南
  - title: 语义差异与 AI 自动摘要
    details: 离线即可解析章节段落改动并生成摘要，也可接入 DeepSeek、千问、GLM 或本地 Ollama。
    link: /guide/ai-commit-assistant
    linkText: AI 摘要配置
  - title: 导师返稿原生修订合并
    details: 以当初送审提交为基准生成原生修订合并稿，侧栏逐条确认并保留原始返稿分支。
    link: /guide/return-merge
    linkText: 返稿合并流程
  - title: 项目管理侧栏与多文档仓库
    details: 整个目录共用去重仓库与远程仓库，各稿件独立分支，左侧文件树快速切换。
    link: /guide/workspace-and-projects
    linkText: 多文档项目
  - title: 多人远程协作
    details: 支持 HTTPS / SSH 连接 GitHub、Gitee、Gitea 与 GitLab，编辑器内完成拉取与推送。
    link: /guide/collaboration
    linkText: 远程协作指南
  - title: Rust 内核与双重数据保护
    details: 分块去重省空间，两段式原子替换与崩溃自动恢复，原生适配 Word 深浅色主题。
    link: /reference/storage-and-backup
    linkText: 存储与安全机制
---

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>界面实拍</h2>
    <p>切换左侧模块查看真实嵌入界面，点击大图可全屏预览。</p>
  </div>
  <GalleryGrid />
</section>

<section class="wg-home-section">
  <div class="wg-section-head">
    <h2>全平台支持</h2>
    <p>Windows、Linux 与 macOS 共用同一套 Rust 内核与 Git 历史格式，仓库可直接跨平台互通。</p>
  </div>
  <div class="wg-platform-grid">
    <div class="wg-platform-card">
      <div>
        <h3>Windows · Word &amp; WPS</h3>
        <p>Windows 10 / 11 x64，支持桌面版 Word（COM 加载项）与 WPS 文字，图形向导一键安装。</p>
      </div>
      <div class="wg-platform-meta">
        <code>WordGit-0.14.0-Setup.exe</code>
        <a href="/WordGit/guide/installation">查看安装 →</a>
      </div>
    </div>
    <div class="wg-platform-card">
      <div>
        <h3>Linux · WPS 文字</h3>
        <p>Linux x86_64 与 WPS 个人版 12.1+，静态链接内核，一条 <code>./install.sh</code> 完成部署。</p>
      </div>
      <div class="wg-platform-meta">
        <code>linux-x86_64.tar.gz</code>
        <a href="/WordGit/guide/wps-and-macos#安装-linux">Linux 指南 →</a>
      </div>
    </div>
    <div class="wg-platform-card">
      <div>
        <h3>macOS · WPS 文字</h3>
        <p>Apple Silicon 与 Intel 通用包，自动适配 WPS 沙盒路径与 LaunchAgent 后台保活。</p>
      </div>
      <div class="wg-platform-meta">
        <code>macos-universal.tar.gz</code>
        <a href="/WordGit/guide/wps-and-macos#安装-macos">macOS 指南 →</a>
      </div>
    </div>
  </div>

  <div class="wg-notice-strip">
    <strong>使用提示：</strong>关键节点修改前建议备份原稿与数据目录；需要原地替换文件的操作请在云盘同步目录之外的本地文件夹进行。详见 <a href="/WordGit/reference/disclaimer">免责声明</a>。
  </div>
</section>
