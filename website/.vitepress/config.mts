import { defineConfig } from 'vitepress'

export default defineConfig({
  lang: 'zh-CN',
  title: 'WordGit',
  description: '为 Microsoft Word 与 WPS 文字打造的本地 Git 版本管理、AI 提交摘要与返稿修订合并插件',
  base: '/WordGit/',
  appearance: 'dark',
  cleanUrls: true,
  lastUpdated: true,

  head: [
    ['link', { rel: 'icon', href: '/WordGit/favicon.ico' }],
    ['meta', { name: 'theme-color', content: '#09090b' }],
  ],

  themeConfig: {
    logo: '/logo-mark.png',
    siteTitle: 'WordGit',

    // Flat top-level navigation following modern docs IA (full TOC lives in doc sidebar)
    nav: [
      { text: '使用手册', link: '/guide/what-is-wordgit', activeMatch: '^/guide/(?!installation)' },
      { text: '下载安装', link: '/guide/installation', activeMatch: '^/guide/installation' },
      { text: '常见问题', link: '/reference/troubleshooting', activeMatch: '^/reference/' },
      {
        text: 'v0.14.0',
        items: [
          { text: '下载发布包（Releases）', link: 'https://github.com/QTH1225/WordGit/releases' },
          { text: '更新日志与发布说明', link: 'https://github.com/QTH1225/WordGit/blob/main/docs/RELEASING.md' },
          { text: '反馈问题（Issues）', link: 'https://github.com/QTH1225/WordGit/issues' },
        ],
      },
    ],

    sidebar: [
      {
        text: '入门指南',
        collapsed: false,
        items: [
          { text: '什么是 WordGit', link: '/guide/what-is-wordgit' },
          { text: '安装与环境要求', link: '/guide/installation' },
          { text: '5 分钟快速上手', link: '/guide/quick-start' },
        ],
      },
      {
        text: '核心工作流',
        collapsed: false,
        items: [
          { text: '版本提交与历史对比', link: '/guide/commits-and-history' },
          { text: '自动摘要与 AI 提交助手', link: '/guide/ai-commit-assistant' },
          { text: '本地分支与合并', link: '/guide/branches' },
          { text: '导师返稿审阅合并', link: '/guide/return-merge' },
        ],
      },
      {
        text: '项目、协作与跨平台',
        collapsed: false,
        items: [
          { text: '项目管理侧栏与多文档项目', link: '/guide/workspace-and-projects' },
          { text: '多人远程协作', link: '/guide/collaboration' },
          { text: 'WPS（Win / Linux / macOS）', link: '/guide/wps-and-macos' },
        ],
      },
      {
        text: '参考与排障',
        collapsed: false,
        items: [
          { text: '功能区按钮速查', link: '/reference/ribbon' },
          { text: '数据位置、压缩与备份', link: '/reference/storage-and-backup' },
          { text: '一键诊断与常见问题', link: '/reference/troubleshooting' },
          { text: '系统架构与安全机制', link: '/reference/architecture' },
          { text: '免责声明与开源许可', link: '/reference/disclaimer' },
        ],
      },
    ],

    socialLinks: [
      { icon: 'github', link: 'https://github.com/QTH1225/WordGit' },
    ],

    search: {
      provider: 'local',
      options: {
        translations: {
          button: {
            buttonText: '搜索文档',
            buttonAriaLabel: '搜索文档',
          },
          modal: {
            noResultsText: '未找到相关内容',
            resetButtonTitle: '清除查询条件',
            footer: {
              selectText: '选择',
              navigateText: '切换',
              closeText: '关闭',
            },
          },
        },
      },
    },

    outline: {
      level: [2, 3],
      label: '本页目录',
    },

    docFooter: {
      prev: '上一篇',
      next: '下一篇',
    },

    lastUpdated: {
      text: '最后更新于',
    },

    darkModeSwitchLabel: '外观',
    lightModeSwitchTitle: '切换到浅色模式',
    darkModeSwitchTitle: '切换到深色模式',
    sidebarMenuLabel: '菜单',
    returnToTopLabel: '回到顶部',
    langMenuLabel: '语言',

    editLink: {
      pattern: 'https://github.com/QTH1225/WordGit/edit/dev/website/:path',
      text: '在 GitHub 上编辑此页',
    },

    footer: {
      message: '基于 GPL-3.0-only 开源许可发布 · WordGit 为本地文档提供 Git 版本管理',
      copyright: 'Copyright © 2026 QTH1225',
    },
  },
})
