const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const source = readFileSync(path.join(__dirname, "..", "src", "HomeEnergyDashboard.Web",
    "Components", "Layout", "ReconnectModal.razor.js"), "utf8");

function createDialog(reconnect, resumeCircuit) {
    function element() {
        return {
            listeners: {},
            addEventListener(name, callback) { this.listeners[name] = callback; }
        };
    }
    const modal = Object.assign(element(), {
        open: false,
        showModal() { this.open = true; },
        close() { this.open = false; },
        classList: { replace() {} }
    });
    const retry = element();
    const resume = element();
    const document = {
        visibilityState: "visible",
        getElementById(id) {
            return {
                "components-reconnect-modal": modal,
                "components-reconnect-button": retry,
                "components-resume-button": resume
            }[id];
        },
        addEventListener() {},
        removeEventListener() {}
    };
    let reloads = 0;
    vm.runInNewContext(source, {
        document,
        Blazor: { reconnect, resumeCircuit },
        location: { reload() { reloads++; } }
    });
    return { modal, retry, getReloads: () => reloads };
}

test("lost connection stays visible after retry failure and cannot be dismissed", async () => {
    const ui = createDialog(async () => { throw new Error("unreachable"); }, async () => false);
    ui.modal.listeners["components-reconnect-state-changed"]({ detail: { state: "show" } });
    await ui.retry.listeners.click();
    let prevented = false;
    ui.modal.listeners.cancel({ preventDefault() { prevented = true; } });
    assert.equal(ui.modal.open, true);
    assert.equal(prevented, true);
    ui.modal.listeners["components-reconnect-state-changed"]({ detail: { state: "hide" } });
    assert.equal(ui.modal.open, false);
});

test("an expired circuit reloads when it cannot be resumed", async () => {
    const ui = createDialog(async () => false, async () => false);
    ui.modal.listeners["components-reconnect-state-changed"]({ detail: { state: "show" } });
    await ui.retry.listeners.click();
    assert.equal(ui.getReloads(), 1);
});
