// Modular Internationalization (i18n) Loader for YingYun Reader
// Add any new language by placing a JSON file in www/locales/<code>.json and registering it below.

(() => {
  'use strict';

  const SUPPORTED_LOCALES = [
    { code: 'zh-TW', label: '繁體中文', dir: 'ltr' },
    { code: 'zh-CN', label: '简体中文', dir: 'ltr' },
    { code: 'en',    label: 'English',  dir: 'ltr' },
    { code: 'ja',    label: '日本語',    dir: 'ltr' },
    { code: 'ko',    label: '한국어',    dir: 'ltr' },
    { code: 'fa',    label: 'فارسی',    dir: 'rtl' },
    { code: 'ar',    label: 'العربية',  dir: 'rtl' },
    { code: 'ru',    label: 'Русский',  dir: 'ltr' },
    { code: 'fr',    label: 'Français', dir: 'ltr' },
    { code: 'th',    label: 'ภาษาไทย',  dir: 'ltr' }
  ];

  function detectBestLocale(systemLocale) {
    const raw = (systemLocale || navigator.language || 'en').toLowerCase().replace('_', '-');
    if (raw.startsWith('zh-tw') || raw.startsWith('zh-hk') || raw.startsWith('zh-mo') || raw.startsWith('zh-hant')) return 'zh-TW';
    if (raw.startsWith('zh')) return 'zh-CN';
    if (raw.startsWith('ja')) return 'ja';
    if (raw.startsWith('ko')) return 'ko';
    if (raw.startsWith('fa') || raw.startsWith('prs')) return 'fa';
    if (raw.startsWith('ar')) return 'ar';
    if (raw.startsWith('ru')) return 'ru';
    if (raw.startsWith('fr')) return 'fr';
    if (raw.startsWith('th')) return 'th';
    return 'en';
  }

  function defaultDirectionForLocale(code) {
    if (code === 'zh-TW' || code === 'zh-CN' || code === 'ja') return 'vertical';
    if (code === 'fa' || code === 'ar') return 'horizontal-rtl';
    return 'horizontal';
  }

  const cache = new Map();
  let currentLang = 'zh-TW';
  let currentDict = {};
  let fallbackDict = {};

  async function fetchLocale(code) {
    if (cache.has(code)) return cache.get(code);
    try {
      const resp = await fetch(`locales/${code}.json`);
      if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
      const json = await resp.json();
      cache.set(code, json);
      return json;
    } catch (_) {
      return {};
    }
  }

  async function setLanguage(code) {
    const valid = SUPPORTED_LOCALES.find(l => l.code === code) ? code : 'zh-TW';
    if (Object.keys(fallbackDict).length === 0) {
      fallbackDict = await fetchLocale('zh-TW');
    }
    currentDict = valid === 'zh-TW' ? fallbackDict : await fetchLocale(valid);
    currentLang = valid;

    const meta = SUPPORTED_LOCALES.find(l => l.code === valid);
    const dir = currentDict.dir || (meta ? meta.dir : 'ltr');
    document.documentElement.lang = valid;
    document.documentElement.dir = dir;
    document.body.classList.toggle('ui-rtl', dir === 'rtl');

    applyDomTranslations();
    return currentDict;
  }

  function t(key, vars = null) {
    let str = currentDict[key] ?? fallbackDict[key] ?? key;
    if (vars && typeof vars === 'object') {
      for (const [k, v] of Object.entries(vars)) {
        str = str.replaceAll(`{${k}}`, String(v));
      }
    }
    return str;
  }

  function applyDomTranslations() {
    document.querySelectorAll('[data-i18n]').forEach(el => {
      const key = el.getAttribute('data-i18n');
      if (key) el.textContent = t(key);
    });
    document.querySelectorAll('[data-i18n-title]').forEach(el => {
      const key = el.getAttribute('data-i18n-title');
      if (key) el.title = t(key);
    });
    document.querySelectorAll('[data-i18n-placeholder]').forEach(el => {
      const key = el.getAttribute('data-i18n-placeholder');
      if (key) el.placeholder = t(key);
    });
  }

  window.I18N = {
    SUPPORTED_LOCALES,
    detectBestLocale,
    defaultDirectionForLocale,
    setLanguage,
    t,
    applyDomTranslations,
    getLanguage: () => currentLang,
    isRtlUi: () => document.documentElement.dir === 'rtl'
  };
})();
