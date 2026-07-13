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
