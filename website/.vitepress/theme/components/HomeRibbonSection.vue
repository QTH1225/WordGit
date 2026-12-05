<script setup lang="ts">
import RibbonShowcase from './RibbonShowcase.vue'
</script>

<template>
  <div class="wg-home-slot">
    <div class="wg-home-slot-inner">
      <div class="wg-section-head">
        <h2>顶部功能区交互导览</h2>
        <p>点击任意按钮，查看 6 组 20 项功能的设计定位与使用时机。</p>
      </div>
      <RibbonShowcase compact />
    </div>
  </div>
</template>

<style scoped>
.wg-home-slot {
  padding: 0 24px 8px;
}

@media (min-width: 640px) {
  .wg-home-slot {
    padding: 0 48px 12px;
  }
}

@media (min-width: 960px) {
  .wg-home-slot {
    padding: 0 64px 16px;
  }
}

.wg-home-slot-inner {
  max-width: 1152px;
  margin: 0 auto;
}
</style>
