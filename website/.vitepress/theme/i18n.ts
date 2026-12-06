import { computed } from 'vue'
import { useData, withBase } from 'vitepress'

export type LocaleKey = 'zh' | 'en'

/**
 * Locale helpers shared by the custom theme components.
 * Chinese is the root locale; English pages live under `/en/`.
 */
export function useLocale() {
  const { lang } = useData()
  const locale = computed<LocaleKey>(() => (lang.value.toLowerCase().startsWith('en') ? 'en' : 'zh'))
  const isEn = computed(() => locale.value === 'en')

  /** Prefix a root-relative site path (e.g. `/guide/x`) with the locale and the site base. */
  function link(path: string): string {
    return withBase(isEn.value ? `/en${path}` : path)
  }

  /** Pick the entry for the current locale from a `{ zh, en }` dictionary. */
  function pick<T>(dict: Record<LocaleKey, T>): T {
    return dict[locale.value]
  }

  return { locale, isEn, link, pick }
}
