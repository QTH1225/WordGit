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

    nav: [
      { text: '首页', link: '/' },
      { text: '下载安装', link: '/guide/installation', activeMatch: '^/guide/installation' },
      {
        text: '使用指南',
        activeMatch: '^/guide/(?!installation)',
        items: [
          {
            text: '快速入门',
            items: [
              { text: '什么是 WordGit', link: '/guide/what-is-wordgit' },
              { text: '5 分钟快速上手', link: '/guide/quick-start' },
              { text: '实战场景最佳实践', link: '/guide/best-practices' },
            ],
          },
          {
            text: '核心工作流',
            items: [
              { text: '版本提交与历史回溯', link: '/guide/commits-and-history' },
              { text: '自动摘要与 AI 提交助手', link: '/guide/ai-commit-assistant' },
              { text: '本地分支与多路线改稿', link: '/guide/branches' },
              { text: '导师返稿与多轮审阅合并', link: '/guide/return-merge' },
            ],
          },
          {
            text: '多文档与跨平台',
            items: [
              { text: '项目侧栏与多文档项目', link: '/guide/workspace-and-projects' },
              { text: '多人远程协作与自建 Git', link: '/guide/collaboration' },
              { text: 'WPS 文字专栏（Win / Linux / macOS）', link: '/guide/wps-and-macos' },
            ],
          },
        ],
      },
      {
        text: '参考与排障',
        activeMatch: '^/reference/(?!changelog)',
        items: [
          { text: '功能区 20 按钮全景速查', link: '/reference/ribbon' },
          { text: '命令行（CLI）与环境变量', link: '/reference/cli' },
          { text: '数据位置、压缩与备份', link: '/reference/storage-and-backup' },
          { text: '一键诊断、错误码与常见问题', link: '/reference/troubleshooting' },
          { text: '系统架构与安全机制', link: '/reference/architecture' },
          { text: '免责声明与开源许可', link: '/reference/disclaimer' },
        ],
      },
      {
        text: 'v0.14.0',
        items: [
          { text: '版本更新日志（Changelog）', link: '/reference/changelog' },
          { text: '下载历史与预发布包（Releases）', link: '/guide/installation' },
          { text: 'GitHub Releases 页面', link: 'https://github.com/QTH1225/WordGit/releases' },
          { text: '参与贡献与开发文档', link: 'https://github.com/QTH1225/WordGit/blob/main/docs/DEVELOPMENT.md' },
          { text: '反馈问题（Issues）', link: 'https://github.com/QTH1225/WordGit/issues' },
        ],
      },
    ],

    sidebar: [
      {
        text: '入门与安装',
        collapsed: false,
        items: [
          { text: '什么是 WordGit', link: '/guide/what-is-wordgit' },
          { text: '下载与安装（Release 直装）', link: '/guide/installation' },
          { text: '5 分钟快速上手', link: '/guide/quick-start' },
        ],
      },
      {
        text: '日常写作与审阅工作流',
        collapsed: false,
        items: [
          { text: '版本提交与历史回溯', link: '/guide/commits-and-history' },
          { text: '自动摘要与 AI 提交助手', link: '/guide/ai-commit-assistant' },
          { text: '本地分支与多路线改稿', link: '/guide/branches' },
          { text: '导师返稿与多轮审阅合并', link: '/guide/return-merge' },
        ],
      },
      {
        text: '多文档、协作与实战场景',
        collapsed: false,
        items: [
          { text: '项目侧栏与多文档项目', link: '/guide/workspace-and-projects' },
          { text: '多人远程协作与自建 Git', link: '/guide/collaboration' },
          { text: 'WPS 文字专栏（Win / Linux / macOS）', link: '/guide/wps-and-macos' },
          { text: '实战场景最佳实践', link: '/guide/best-practices' },
        ],
      },
      {
        text: '参考手册与排障',
        collapsed: false,
        items: [
          { text: '功能区 20 按钮全景速查', link: '/reference/ribbon' },
          { text: '命令行（CLI）与环境变量', link: '/reference/cli' },
          { text: '数据位置、压缩与备份', link: '/reference/storage-and-backup' },
          { text: '一键诊断、错误码与常见问题', link: '/reference/troubleshooting' },
        ],
      },
      {
        text: '架构、版本与开源',
        collapsed: false,
        items: [
          { text: '版本更新日志（Changelog）', link: '/reference/changelog' },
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
      message:
        '基于 GPL-3.0-only 开源许可发布 · WordGit 为本地文档提供 Git 版本管理 · <a href="/WordGit/reference/disclaimer">免责声明</a>',
      copyright: 'Copyright © 2026 QTH1225',
    },
  },
})
