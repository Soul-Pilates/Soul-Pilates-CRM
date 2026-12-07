# Agent Context: Frontend Architecture

## Responsibilities
This directory contains the static-first Astro application tailored with Bootstrap 5 and jQuery for CRM administration and public booking.

## Critical Files & Relationships
- `src/pages/admin/*.astro`: These are the protected backend administration pages. They rely heavily on `localStorage.getItem('token')` for JWT verification before dispatching jQuery AJAX requests.
- `src/pages/booking.astro`: The public-facing booking portal. It reads available class capacity via public endpoints but invokes checkout APIs via authorized routes (mocked client in dev mode).
- `.env`: Holds `PUBLIC_API_URL`. All `.astro` files reference this dynamically utilizing `import.meta.env.PUBLIC_API_URL` to avoid hardcoded ports. If you add new external services, register them here prefixed with `PUBLIC_`.

## Future AI Agents Keep In Mind
- **CORS Dependency**: Ensure the backend `Program.cs` explicitly whitelists the frontend Astro dev/prod ports or uses `AllowAll`.
- **Astro Build Paradigm**: Avoid placing server-side Node.js logic inside the client-side `<script>` tags. Use standard decoupled AJAX patterns to hit the centralized backend.
- **i18n is NOT automatic — new pages must be wired up by hand.** `src/i18n/index.js` provides `t(key, params)`, `getLocale()`, `setLocale()`, `translatePage()`. `AdminLayout.astro` / `InstructorLayout.astro` already call `translatePage()` on load and on a `sp-locale-change` window event, and already render the language-switcher button — new pages under those layouts get that for free. What you must still do yourself on every new admin/instructor/reception page or feature:
  - Tag static text with `data-i18n="<area>.<pageKey>.<key>"` (keep the English text as the element's fallback content), `data-i18n-placeholder` for input placeholders, `data-i18n-aria` for aria-labels.
  - For script-generated text, `import { t, getLocale, translatePage } from '/src/i18n/index.js'` and either call `t('...')` or inline `getLocale() === 'vi' ? '...' : '...'` (see `src/pages/booking.astro` for the reference pattern).
  - Create a NEW pair of files under `src/i18n/pages/` — `<area>-<page-key>.en.json` / `.vi.json` — rather than editing the shared `src/i18n/en.json`/`vi.json` directly. Top-level key must be `"admin"` or `"instructor"`; `index.js` deep-merges every file under `src/i18n/pages/*.{en,vi}.json` automatically at build time (via `import.meta.glob`), so a new pair is picked up with no other wiring.
  - Gotcha: `translatePage()` does `el.textContent = t(key)`, which destroys any nested element (e.g. an `<a>` inside a `<p>`). Split text containing nested markup into sibling elements, each with its own key, instead of one key on the wrapper.
  - Nothing currently warns you if you ship a page without doing this — it will silently render English-only. If a lint/CI check for untranslated strings gets added later, it'll live in this section too.
