import { h } from 'vue'
import type { Theme } from 'vitepress'
import DefaultTheme from 'vitepress/theme'
import HomeHeroVisual from './components/HomeHeroVisual.vue'
import HomeHeroActions from './components/HomeHeroActions.vue'
import HomeRibbonSection from './components/HomeRibbonSection.vue'
import HomeFeatureBento from './components/HomeFeatureBento.vue'
import HomeBottomCta from './components/HomeBottomCta.vue'
import GalleryGrid from './components/GalleryGrid.vue'
import WorkflowDemo from './components/WorkflowDemo.vue'
import ReleaseDownload from './components/ReleaseDownload.vue'
import RibbonShowcase from './components/RibbonShowcase.vue'
import ThemedShot from './components/ThemedShot.vue'
import './style.css'

export default {
  extends: DefaultTheme,
  Layout() {
    return h(DefaultTheme.Layout, null, {
      'home-hero-info-after': () => h(HomeHeroActions),
      'home-hero-image': () => h(HomeHeroVisual),
      'home-hero-after': () => h(HomeRibbonSection),
    })
  },
  enhanceApp({ app }) {
    app.component('GalleryGrid', GalleryGrid)
    app.component('WorkflowDemo', WorkflowDemo)
    app.component('HomeFeatureBento', HomeFeatureBento)
    app.component('HomeBottomCta', HomeBottomCta)
    app.component('ReleaseDownload', ReleaseDownload)
    app.component('RibbonShowcase', RibbonShowcase)
    app.component('ThemedShot', ThemedShot)
  },
} satisfies Theme
