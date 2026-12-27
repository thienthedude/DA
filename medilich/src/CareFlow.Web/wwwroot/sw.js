const CACHE_NAME = "careflow-static-v4";
const STATIC_ASSETS = [
    "/css/careflow.css",
    "/js/careflow-ui.js",
    "/js/careflow-neural.js",
    "/js/careflow-realtime.js",
    "/icons/careflow-icon.svg",
    "/manifest.webmanifest"
];

self.addEventListener("install", event => {
    event.waitUntil(
        caches.open(CACHE_NAME).then(cache => cache.addAll(STATIC_ASSETS)).catch(() => {})
    );
    self.skipWaiting();
});

self.addEventListener("activate", event => {
    event.waitUntil(
        caches.keys().then(keys =>
            Promise.all(keys.filter(k => k !== CACHE_NAME).map(k => caches.delete(k)))
        )
    );
    self.clients.claim();
});

self.addEventListener("fetch", event => {
    const req = event.request;
    if (req.method !== "GET") return;
    const url = new URL(req.url);
    if (url.origin !== self.location.origin) return;

    // Never cache live API, SignalR hubs, or dynamic HTML pages so clinical data stays 100% real-time
    if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/hubs/")) return;

    const isStatic = url.pathname.startsWith("/css/") ||
                     url.pathname.startsWith("/js/") ||
                     url.pathname.startsWith("/icons/") ||
                     url.pathname === "/manifest.webmanifest";

    if (isStatic) {
        event.respondWith(
            fetch(req)
                .then(resp => {
                    if (resp && resp.ok) {
                        const copy = resp.clone();
                        caches.open(CACHE_NAME).then(c => c.put(req, copy)).catch(() => {});
                    }
                    return resp;
                })
                .catch(() => caches.match(req))
        );
    }
});
