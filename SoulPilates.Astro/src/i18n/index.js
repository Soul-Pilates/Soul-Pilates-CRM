/**
 * Soul Pilates — i18n Helper Module
 * 
 * Usage (client-side):
 *   import { t, setLocale, getLocale } from '/src/i18n/index.js';
 *   
 *   // Get a translation
 *   t('booking.viewDetails') → "View Details"
 *   
 *   // With interpolation
 *   t('booking.spotsLeft', { available: 3, total: 10 }) → "3 / 10 spots left"
 *   
 *   // Switch language
 *   setLocale('vi');
 */

import en from './en.json';
import vi from './vi.json';

// ── Per-page namespace files (admin / instructor backend) ──────────────────
// Each page owns its own pair of files under ./pages/ (e.g.
// admin-clients.en.json / admin-clients.vi.json) so translating many pages
// in parallel never means multiple edits landing on the same shared JSON
// file. Every file's top-level key must be "admin" or "instructor" and its
// second-level key must be that page's assigned page-key — deep-merged here
// into the same dictionaries used by the public-site translations above.
const enPages = import.meta.glob('./pages/*.en.json', { eager: true });
const viPages = import.meta.glob('./pages/*.vi.json', { eager: true });

function deepMerge(target, source) {
  for (const key of Object.keys(source)) {
    if (
      source[key] && typeof source[key] === 'object' && !Array.isArray(source[key]) &&
      target[key] && typeof target[key] === 'object' && !Array.isArray(target[key])
    ) {
      deepMerge(target[key], source[key]);
    } else {
      target[key] = source[key];
    }
  }
  return target;
}

for (const mod of Object.values(enPages)) deepMerge(en, mod.default ?? mod);
for (const mod of Object.values(viPages)) deepMerge(vi, mod.default ?? mod);

const locales = { en, vi };
const STORAGE_KEY = 'sp_lang';
const DEFAULT_LOCALE = 'en';

/** Get current locale from localStorage */
export function getLocale() {
  if (typeof window === 'undefined') return DEFAULT_LOCALE;
  return localStorage.getItem(STORAGE_KEY) || DEFAULT_LOCALE;
}

/** Set locale and persist */
export function setLocale(locale) {
  if (!locales[locale]) return;
  localStorage.setItem(STORAGE_KEY, locale);
  document.documentElement.setAttribute('lang', locale);
  // Dispatch event so components can reactively update
  window.dispatchEvent(new CustomEvent('sp-locale-change', { detail: { locale } }));
}

/**
 * Translate a dotted key path with optional interpolation.
 * @param {string} key - Dot-separated key, e.g. "booking.spotsLeft"
 * @param {Object} [params] - Interpolation values, e.g. { available: 3, total: 10 }
 * @returns {string} Translated string or the key itself as fallback
 */
export function t(key, params = {}) {
  const locale = getLocale();
  const dict = locales[locale] || locales[DEFAULT_LOCALE];
  
  // Traverse the key path
  const parts = key.split('.');
  let value = dict;
  for (const part of parts) {
    if (value && typeof value === 'object' && part in value) {
      value = value[part];
    } else {
      // Fallback to English if key not found in current locale
      let fallback = locales[DEFAULT_LOCALE];
      for (const p of parts) {
        if (fallback && typeof fallback === 'object' && p in fallback) {
          fallback = fallback[p];
        } else {
          return key; // Key not found anywhere
        }
      }
      value = fallback;
      break;
    }
  }
  
  if (typeof value !== 'string') return key;
  
  // Interpolate {variable} placeholders
  return value.replace(/\{(\w+)\}/g, (_, varName) => {
    return params[varName] !== undefined ? String(params[varName]) : `{${varName}}`;
  });
}

/**
 * Translate all elements with [data-i18n] attribute in the DOM.
 * Called on locale change to update static text elements.
 * 
 * Usage in HTML:
 *   <span data-i18n="booking.viewDetails"></span>
 *   <span data-i18n="booking.spotsLeft" data-i18n-params='{"available":3,"total":10}'></span>
 */
export function translatePage() {
  document.querySelectorAll('[data-i18n]').forEach(el => {
    const key = el.getAttribute('data-i18n');
    const paramsStr = el.getAttribute('data-i18n-params');
    const params = paramsStr ? JSON.parse(paramsStr) : {};
    el.textContent = t(key, params);
  });
  
  // Also translate placeholders
  document.querySelectorAll('[data-i18n-placeholder]').forEach(el => {
    const key = el.getAttribute('data-i18n-placeholder');
    el.placeholder = t(key);
  });
  
  // Also translate aria-labels
  document.querySelectorAll('[data-i18n-aria]').forEach(el => {
    const key = el.getAttribute('data-i18n-aria');
    el.setAttribute('aria-label', t(key));
  });

  // Also translate native title= tooltips
  document.querySelectorAll('[data-i18n-title]').forEach(el => {
    const key = el.getAttribute('data-i18n-title');
    el.setAttribute('title', t(key));
  });
}

/** Available locales list */
export function getAvailableLocales() {
  return Object.keys(locales);
}

/** Get locale display name */
export function getLocaleDisplayName(locale) {
  const names = { en: 'English', vi: 'Tiếng Việt' };
  return names[locale] || locale;
}
