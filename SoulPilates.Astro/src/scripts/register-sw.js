// ─── Service worker registration ──────────────────────────────────────────
//
// Imported once by AdminLayout.astro. Responsibilities:
//   1. Register /sw.js at the broadest scope ("/") so the same worker
//      controls both /admin/* and the public booking portal.
//   2. Listen for an updated worker landing in `waiting` state and surface a
//      "Refresh to update" toast that, when clicked, posts SKIP_WAITING to
//      activate the new SW immediately.
//   3. Gracefully no-op in browsers without SW support (very rare in 2026
//      but worth doing — the page still works as a plain SPA).
//
// We register on the `load` event so it never delays the first paint.

(function () {
  if (!("serviceWorker" in navigator)) return;

  // Only register from a secure context. Localhost is allowed by spec; in
  // production this is gated by HTTPS, which the reverse proxy provides.
  if (!window.isSecureContext && location.hostname !== "localhost") return;

  window.addEventListener("load", async () => {
    try {
      const registration = await navigator.serviceWorker.register("/sw.js", {
        scope: "/",
        // Always byte-check /sw.js AND its imports against the network so a
        // stale worker can never pin the app to old, possibly-freezing code.
        updateViaCache: "none",
      });

      // Check for a newer worker right now, not just on the hourly timer.
      // This is what lets a device stuck on old code pick up a fix on the
      // very next launch instead of waiting up to an hour.
      registration.update().catch(() => {});

      // If a fixed worker is already installed and waiting from a previous
      // launch, activate it immediately — no toast, no delay. The
      // controllerchange handler below reloads onto the fresh assets.
      if (registration.waiting) {
        registration.waiting.postMessage({ type: "SKIP_WAITING" });
      }

      // A newly-downloaded worker: as soon as it finishes installing, take it
      // over right away. Prioritises getting off stale code over showing a
      // polite toast.
      registration.addEventListener("updatefound", () => {
        const installing = registration.installing;
        if (!installing) return;
        installing.addEventListener("statechange", () => {
          if (
            installing.state === "installed" &&
            navigator.serviceWorker.controller // an old SW controls the page → this is an update
          ) {
            installing.postMessage({ type: "SKIP_WAITING" });
          }
        });
      });

      // Periodic update check — re-fetches /sw.js and the manifest every
      // hour while the app is open. Cheap; no-ops when nothing changes.
      setInterval(() => registration.update().catch(() => {}), 60 * 60 * 1000);
    } catch (err) {
      console.warn("[sw] registration failed:", err);
    }
  });

  // When the new SW takes control, reload once so the page is served by it.
  // We track whether we initiated the reload to avoid an infinite refresh
  // loop in edge cases (e.g. user has multiple tabs open).
  let reloading = false;
  navigator.serviceWorker.addEventListener("controllerchange", () => {
    if (reloading) return;
    reloading = true;
    window.location.reload();
  });
})();
