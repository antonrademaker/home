const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const root = path.join(__dirname, "..", "src", "HomeEnergyDashboard.Web", "wwwroot");
const workerSource = readFileSync(path.join(root, "service-worker.js"), "utf8");
const offlineHtml = readFileSync(path.join(root, "offline.html"), "utf8");
const scope = "https://example.test/energy/";

function createWorker({ redirectOffline = false } = {}) {
    const handlers = {};
    const stores = new Map();
    const caches = {
        async keys() { return [...stores.keys()]; },
        async open(name) {
            if (!stores.has(name)) stores.set(name, new Map());
            const store = stores.get(name);
            return {
                async addAll(requests) {
                    for (const request of requests) {
                        if (redirectOffline && request.redirect === "error") throw new Error("redirected");
                        store.set(request.url, offlineHtml);
                    }
                },
                async match(url) { return store.get(url); }
            };
        },
        async delete(name) { return stores.delete(name); }
    };
    let network = async () => ({ status: 200, body: "SYNTHETIC_FORBIDDEN_READING_98123" });
    vm.runInNewContext(workerSource, {
        URL,
        Request,
        caches,
        fetch: request => network(request),
        self: {
            registration: { scope },
            clients: { async claim() {} },
            addEventListener(name, callback) { handlers[name] = callback; }
        }
    });
    return {
        stores,
        setNetwork(handler) { network = handler; },
        async lifecycle(name) {
            let pending;
            handlers[name]({ waitUntil(promise) { pending = promise; } });
            await pending;
        },
        async request(url, mode) {
            let response;
            handlers.fetch({ request: { url, mode }, respondWith(promise) { response = promise; } });
            return response ? await response : undefined;
        }
    };
}

test("offline navigation never caches dashboard data or intercepts API requests", async () => {
    const worker = createWorker();
    await worker.lifecycle("install");
    await worker.lifecycle("activate");
    const live = await worker.request(scope, "navigate");
    assert.equal(live.body, "SYNTHETIC_FORBIDDEN_READING_98123");
    assert.equal(await worker.request(`${scope}api/dashboard`, "cors"), undefined);

    worker.setNetwork(async () => { throw new Error("unreachable"); });
    assert.match(await worker.request(scope, "navigate"), /Dashboard disconnected/);
    const entries = [...worker.stores.values()].flatMap(store => [...store.entries()]);
    assert.deepEqual(entries.map(([url]) => url), [`${scope}offline.html`]);
    assert.ok(entries.every(([url, body]) => !`${url}${body}`.includes("SYNTHETIC_FORBIDDEN")));
});

test("reachable error responses are preserved and other scopes are ignored", async () => {
    const worker = createWorker();
    await worker.lifecycle("install");
    worker.setNetwork(async () => ({ status: 401, body: "Authentication required" }));
    assert.equal((await worker.request(scope, "navigate")).status, 401);
    assert.equal(await worker.request("https://example.test/other/", "navigate"), undefined);
});

test("a redirected offline asset fails installation instead of caching an authentication page", async () => {
    const worker = createWorker({ redirectOffline: true });
    await assert.rejects(worker.lifecycle("install"), /redirected/);
    assert.equal(worker.stores.size, 0);
});
