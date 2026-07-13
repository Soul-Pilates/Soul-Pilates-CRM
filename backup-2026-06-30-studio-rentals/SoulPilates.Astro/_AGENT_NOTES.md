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
