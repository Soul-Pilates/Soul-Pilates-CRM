/**
 * Shared toast helper for the customer portal.
 *
 * Usage:
 *   import { toast } from '/src/utils/toast.js';
 *   toast.success('Saved');
 *   toast.error('Could not load');
 *   toast('Custom message', { duration: 5000 });
 */

let host = null;

function ensureHost() {
  if (host && document.body.contains(host)) return host;
  host = document.createElement('div');
  host.className = 'sp-toast-host';
  host.setAttribute('role', 'status');
  host.setAttribute('aria-live', 'polite');
  host.setAttribute('aria-atomic', 'true');
  document.body.appendChild(host);
  return host;
}

function show(message, { variant = '', duration = 3000 } = {}) {
  const node = document.createElement('div');
  node.className = 'sp-toast' + (variant ? ' ' + variant : '');
  if (variant === 'success') {
    node.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><polyline points="20 6 9 17 4 12"/></svg><span></span>`;
  } else if (variant === 'error') {
    node.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="12"/><line x1="12" y1="16" x2="12.01" y2="16"/></svg><span></span>`;
  } else {
    node.innerHTML = `<span></span>`;
  }
  node.querySelector('span').textContent = message;

  ensureHost().appendChild(node);

  setTimeout(() => {
    node.classList.add('exiting');
    setTimeout(() => node.remove(), 250);
  }, duration);
}

export function toast(message, opts) { show(message, opts); }
toast.success = (m, opts) => show(m, { ...opts, variant: 'success' });
toast.error = (m, opts) => show(m, { ...opts, variant: 'error' });
