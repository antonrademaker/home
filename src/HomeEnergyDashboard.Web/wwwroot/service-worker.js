const cachePrefix = `home-energy-dashboard-offline:${encodeURIComponent(self.registration.scope)}:`;
const cacheName = `${cachePrefix}v1`;
const offlineUrl = new URL("offline.html", self.registration.scope).href;

self.addEventListener("install", event => {
    event.waitUntil((async () => {
        const existed = (await caches.keys()).includes(cacheName);
        const cache = await caches.open(cacheName);
        try {
            await cache.addAll([new Request(offlineUrl, { redirect: "error" })]);
        } catch (error) {
            if (!existed) {
                await caches.delete(cacheName);
            }
            throw error;
        }
    })());
});

self.addEventListener("activate", event => {
    event.waitUntil((async () => {
        const names = await caches.keys();
        await Promise.all(names.filter(name => name.startsWith(cachePrefix) && name !== cacheName)
            .map(name => caches.delete(name)));
        await self.clients.claim();
    })());
});

self.addEventListener("fetch", event => {
    const url = new URL(event.request.url);
    if (event.request.mode !== "navigate" || !url.href.startsWith(self.registration.scope)) {
        return;
    }

    event.respondWith((async () => {
        try {
            return await fetch(event.request);
        } catch (error) {
            const cache = await caches.open(cacheName);
            const fallback = await cache.match(offlineUrl);
            if (!fallback) {
                throw error;
            }
            return fallback;
        }
    })());
});
