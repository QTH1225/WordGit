import { defineConfig, type DefaultTheme } from 'vitepress'
import { buildSeoHead, enrichPageData, resolveSiteUrl, writeRobotsTxt } from './seo'

const GITHUB = 'https://github.com/QTH1225/WordGit'
const DEFAULT_SITE_URL = 'https://wordgit.cn'
const pagesUrl = process.env.WORDGIT_PAGES_URL || DEFAULT_SITE_URL
const base = `${new URL(pagesUrl).pathname.replace(/\/+$/, '')}/`
const siteUrl = resolveSiteUrl(pagesUrl, base)

// ---------------------------------------------------------------------------
// 简体中文（根语言）
// ---------------------------------------------------------------------------

const zhNav: DefaultTheme.NavItem[] = [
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
      { text: '功能区 19 按钮全景速查', link: '/reference/ribbon' },
      { text: '命令行（CLI）与环境变量', link: '/reference/cli' },
      { text: '数据位置、压缩与备份', link: '/reference/storage-and-backup' },
      { text: '一键诊断、错误码与常见问题', link: '/reference/troubleshooting' },
      { text: '系统架构与安全机制', link: '/reference/architecture' },
      { text: '免责声明与开源许可', link: '/reference/disclaimer' },
    ],
  },
  {
    text: 'v0.15.2',
    items: [
      { text: '版本更新日志（Changelog）', link: '/reference/changelog' },
      { text: '下载历史与预发布包（Releases）', link: '/guide/installation' },
      { text: 'GitHub Releases 页面', link: `${GITHUB}/releases` },
      { text: '参与贡献（CONTRIBUTING）', link: `${GITHUB}/blob/main/.github/CONTRIBUTING.md` },
      { text: '反馈问题（Issues）', link: `${GITHUB}/issues` },
    ],
  },
  { text: '关于作者', link: '/about', activeMatch: '^/about' },
]

const zhSidebar: DefaultTheme.SidebarItem[] = [
  {
    text: '入门与安装',
    collapsed: false,
    items: [
      { text: '什么是 WordGit', link: '/guide/what-is-wordgit' },
      { text: '下载与安装', link: '/guide/installation' },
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
      { text: '导师返稿与审阅合并', link: '/guide/return-merge' },
    ],
  },
  {
    text: '多文档、协作与实战场景',
    collapsed: false,
    items: [
      { text: '项目侧栏与多文档项目', link: '/guide/workspace-and-projects' },
      { text: '多人协作与自建 Git', link: '/guide/collaboration' },
      { text: 'WPS 专栏（Win / Linux / Mac）', link: '/guide/wps-and-macos' },
      { text: '实战场景最佳实践', link: '/guide/best-practices' },
    ],
  },
  {
    text: '参考手册与排障',
    collapsed: false,
    items: [
      { text: '功能区 19 按钮速查', link: '/reference/ribbon' },
      { text: '命令行与环境变量', link: '/reference/cli' },
      { text: '数据位置、压缩与备份', link: '/reference/storage-and-backup' },
      { text: '诊断、错误码与排障', link: '/reference/troubleshooting' },
    ],
  },
  {
    text: '架构、版本与开源',
    collapsed: false,
    items: [
      { text: '版本更新日志', link: '/reference/changelog' },
      { text: '系统架构与安全机制', link: '/reference/architecture' },
      { text: '免责声明与开源许可', link: '/reference/disclaimer' },
      { text: '关于作者与赞赏', link: '/about' },
    ],
  },
]

// ---------------------------------------------------------------------------
// English (/en/)
// ---------------------------------------------------------------------------

const enNav: DefaultTheme.NavItem[] = [
  { text: 'Home', link: '/en/' },
  { text: 'Download', link: '/en/guide/installation', activeMatch: '^/en/guide/installation' },
  {
    text: 'Guide',
    activeMatch: '^/en/guide/(?!installation)',
    items: [
      {
        text: 'Getting Started',
        items: [
          { text: 'What Is WordGit', link: '/en/guide/what-is-wordgit' },
          { text: '5-Minute Quick Start', link: '/en/guide/quick-start' },
          { text: 'Best Practices for Real-World Scenarios', link: '/en/guide/best-practices' },
        ],
      },
      {
        text: 'Core Workflows',
        items: [
          { text: 'Commits & History', link: '/en/guide/commits-and-history' },
          { text: 'Auto Summaries & AI Commit Assistant', link: '/en/guide/ai-commit-assistant' },
          { text: 'Local Branches & Alternate Drafts', link: '/en/guide/branches' },
          { text: 'Merging Advisor Feedback & Review Rounds', link: '/en/guide/return-merge' },
        ],
      },
      {
        text: 'Projects & Platforms',
        items: [
          { text: 'Project Panel & Multi-Document Projects', link: '/en/guide/workspace-and-projects' },
          { text: 'Remote Collaboration & Self-Hosted Git', link: '/en/guide/collaboration' },
          { text: 'WPS Writer (Windows / Linux / macOS)', link: '/en/guide/wps-and-macos' },
        ],
      },
    ],
  },
  {
    text: 'Reference',
    activeMatch: '^/en/reference/(?!changelog)',
    items: [
      { text: 'Ribbon Reference: All 19 Buttons', link: '/en/reference/ribbon' },
      { text: 'CLI & Environment Variables', link: '/en/reference/cli' },
      { text: 'Data Location, Compression & Backup', link: '/en/reference/storage-and-backup' },
      { text: 'Diagnostics, Error Codes & FAQ', link: '/en/reference/troubleshooting' },
      { text: 'Architecture & Security', link: '/en/reference/architecture' },
      { text: 'Disclaimer & License', link: '/en/reference/disclaimer' },
    ],
  },
  {
    text: 'v0.15.2',
    items: [
      { text: 'Changelog', link: '/en/reference/changelog' },
      { text: 'Release History & Pre-releases', link: '/en/guide/installation' },
      { text: 'GitHub Releases', link: `${GITHUB}/releases` },
      { text: 'Contributing Guide', link: `${GITHUB}/blob/main/.github/CONTRIBUTING.md` },
      { text: 'Report an Issue', link: `${GITHUB}/issues` },
    ],
  },
  { text: 'About', link: '/en/about', activeMatch: '^/en/about' },
]

const enSidebar: DefaultTheme.SidebarItem[] = [
  {
    text: 'Getting Started',
    collapsed: false,
    items: [
      { text: 'What Is WordGit', link: '/en/guide/what-is-wordgit' },
      { text: 'Download & Install', link: '/en/guide/installation' },
      { text: '5-Minute Quick Start', link: '/en/guide/quick-start' },
    ],
  },
  {
    text: 'Writing & Review Workflows',
    collapsed: false,
    items: [
      { text: 'Commits & History', link: '/en/guide/commits-and-history' },
      { text: 'AI Commit Assistant', link: '/en/guide/ai-commit-assistant' },
      { text: 'Local Branches & Drafts', link: '/en/guide/branches' },
      { text: 'Merging Advisor Feedback', link: '/en/guide/return-merge' },
    ],
  },
  {
    text: 'Projects & Collaboration',
    collapsed: false,
    items: [
      { text: 'Multi-Document Projects', link: '/en/guide/workspace-and-projects' },
      { text: 'Remote & Self-Hosted Git', link: '/en/guide/collaboration' },
      { text: 'WPS (Win / Linux / macOS)', link: '/en/guide/wps-and-macos' },
      { text: 'Real-World Scenarios', link: '/en/guide/best-practices' },
    ],
  },
  {
    text: 'Reference & Troubleshooting',
    collapsed: false,
    items: [
      { text: 'Ribbon: All 19 Buttons', link: '/en/reference/ribbon' },
      { text: 'CLI & Environment', link: '/en/reference/cli' },
      { text: 'Storage, Compaction & Backup', link: '/en/reference/storage-and-backup' },
      { text: 'Diagnostics & FAQ', link: '/en/reference/troubleshooting' },
    ],
  },
  {
    text: 'Architecture & License',
    collapsed: false,
    items: [
      { text: 'Changelog', link: '/en/reference/changelog' },
      { text: 'Architecture & Security', link: '/en/reference/architecture' },
      { text: 'Disclaimer & License', link: '/en/reference/disclaimer' },
      { text: 'About the Author', link: '/en/about' },
    ],
  },
]

export default defineConfig({
  base,
  appearance: 'dark',
  cleanUrls: true,
  lastUpdated: true,

  sitemap: {
    hostname: siteUrl,
  },

  head: [
    ['link', { rel: 'icon', href: `${base}favicon.ico` }],
    ['link', { rel: 'apple-touch-icon', href: `${base}logo-mark.png` }],
    ['meta', { name: 'theme-color', content: '#09090b' }],
    ['meta', { name: 'application-name', content: 'WordGit' }],
  ],

  transformPageData(pageData, ctx) {
    enrichPageData(pageData, ctx)
  },

  transformHead(ctx) {
    return buildSeoHead(ctx, siteUrl)
  },

  buildEnd(siteConfig) {
    writeRobotsTxt(siteConfig, siteUrl)
  },

  locales: {
    root: {
      label: '简体中文',
      lang: 'zh-CN',
      title: 'WordGit',
      titleTemplate: ':title | WordGit 文档版本管理',
      description: '为 Microsoft Word 与 WPS 文字打造的本地 Git 版本管理、AI 提交摘要与返稿修订合并插件',
      themeConfig: {
        nav: zhNav,
        sidebar: zhSidebar,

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
        skipToContentLabel: '跳转到内容',

        notFound: {
          title: '页面未找到',
          quote: '这个页面可能已被移动或删除，可以返回首页或从侧栏重新查找。',
          linkLabel: '返回首页',
          linkText: '返回首页',
        },

        editLink: {
          pattern: `${GITHUB}/edit/dev/website/:path`,
          text: '在 GitHub 上编辑此页',
        },

        footer: {
          message:
            `基于 GPL-3.0-only 开源许可发布 · WordGit 为本地文档提供 Git 版本管理 · <a href="${base}about">关于作者</a> · <a href="${base}reference/disclaimer">免责声明</a>`,
          copyright: 'Copyright © 2026 QTH1225',
        },
      },
    },

    en: {
      label: 'English',
      lang: 'en-US',
      link: '/en/',
      title: 'WordGit',
      titleTemplate: ':title | WordGit for Word & WPS',
      description:
        'Local Git version control, AI commit summaries and reviewer-feedback merging for Microsoft Word and WPS Writer',
      themeConfig: {
        nav: enNav,
        sidebar: enSidebar,

        outline: {
          level: [2, 3],
          label: 'On this page',
        },

        docFooter: {
          prev: 'Previous page',
          next: 'Next page',
        },

        lastUpdated: {
          text: 'Last updated',
        },

        darkModeSwitchLabel: 'Appearance',
        lightModeSwitchTitle: 'Switch to light theme',
        darkModeSwitchTitle: 'Switch to dark theme',
        sidebarMenuLabel: 'Menu',
        returnToTopLabel: 'Return to top',
        langMenuLabel: 'Change language',
        skipToContentLabel: 'Skip to content',

        notFound: {
          title: 'PAGE NOT FOUND',
          quote: 'This page may have been moved or removed. Go back home or find it again from the sidebar.',
          linkLabel: 'Go to home',
          linkText: 'Take me home',
        },

        editLink: {
          pattern: `${GITHUB}/edit/dev/website/:path`,
          text: 'Edit this page on GitHub',
        },

        footer: {
          message:
            `Released under the GPL-3.0-only license · WordGit brings Git version control to local documents · <a href="${base}en/about">About</a> · <a href="${base}en/reference/disclaimer">Disclaimer</a>`,
          copyright: 'Copyright © 2026 QTH1225',
        },
      },
    },
  },

  themeConfig: {
    logo: '/logo-mark.png',
    siteTitle: 'WordGit',

    socialLinks: [{ icon: 'github', link: GITHUB }],

    search: {
      provider: 'local',
      options: {
        locales: {
          root: {
            translations: {
              button: {
                buttonText: '搜索文档',
                buttonAriaLabel: '搜索文档',
              },
              modal: {
                displayDetails: '显示详细列表',
                backButtonTitle: '关闭搜索',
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
          en: {
            translations: {
              button: {
                buttonText: 'Search docs',
                buttonAriaLabel: 'Search docs',
              },
              modal: {
                displayDetails: 'Display detailed list',
                backButtonTitle: 'Close search',
                noResultsText: 'No results for',
                resetButtonTitle: 'Clear query',
                footer: {
                  selectText: 'to select',
                  navigateText: 'to navigate',
                  closeText: 'to close',
                },
              },
            },
          },
        },
      },
    },
  },
})
