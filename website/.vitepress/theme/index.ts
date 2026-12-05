import { h } from 'vue'
import type { Theme } from 'vitepress'
import DefaultTheme from 'vitepress/theme'
import HomeHeroVisual from './components/HomeHeroVisual.vue'
import GalleryGrid from './components/GalleryGrid.vue'
import ReleaseDownload from './components/ReleaseDownload.vue'
import RibbonShowcase from './components/RibbonShowcase.vue'
import './style.css'

export default {
  extends: DefaultTheme,
  Layout() {
    return h(DefaultTheme.Layout, null, {
      'home-hero-image': () => h(HomeHeroVisual),
    })
  },
  enhanceApp({ app }) {
    app.component('GalleryGrid', GalleryGrid)
    app.component('ReleaseDownload', ReleaseDownload)
    app.component('RibbonShowcase', RibbonShowcase)
  },
} satisfies Theme
