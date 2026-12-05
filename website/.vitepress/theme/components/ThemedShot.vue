<script setup lang="ts">
import { withBase } from 'vitepress'

defineProps<{
  file: string
  alt: string
}>()
</script>

<template>
  <span class="wg-themed-shot">
    <img class="wg-shot-light" :src="withBase(`/images/${file}`)" :alt="alt" loading="lazy" />
    <img class="wg-shot-dark" :src="withBase(`/images/dark/${file}`)" :alt="alt" loading="lazy" />
  </span>
</template>

<style scoped>
.wg-themed-shot {
  display: block;
}
</style>
