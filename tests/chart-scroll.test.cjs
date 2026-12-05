const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const source = readFileSync(path.join(__dirname, "..", "src", "HomeEnergyDashboard.Web",
    "wwwroot", "chart-scroll.js"), "utf8");

function createChart({ fraction = 0.75, width = 300, ready = true } = {}) {
    const chart = {
        isConnected: true,
        dataset: { scrollKey: "today:18", currentFraction: String(fraction) },
        clientWidth: width,
        scrollLeft: 0,
        querySelectorAll() {
            return [{
                dataset: { plotLeft: "40", plotWidth: "808" },
                viewBox: { baseVal: { width: 864 } },
                getBoundingClientRect: () => ({ width: ready ? 864 : 0 })
            }];
        }
    };
    let mutate;
    let resize;
    vm.runInNewContext(source, {
        document: { body: {}, querySelectorAll: () => [chart] },
        MutationObserver: class {
            constructor(callback) { mutate = callback; }
            observe() {}
        },
        ResizeObserver: class {
            constructor(callback) { resize = callback; }
            observe() {}
            unobserve() {}
        },
        requestAnimationFrame(callback) { callback(); }
    });
    return {
        chart,
        mutate: () => mutate(),
        resize: () => resize([{ target: chart }]),
        makeReady: () => { ready = true; }
    };
}

test("solar opens at the current hour and preserves manual scrolling until the hour changes", () => {
    const ui = createChart();
    assert.equal(ui.chart.scrollLeft, 546);
    ui.chart.scrollLeft = 120;
    ui.mutate();
    assert.equal(ui.chart.scrollLeft, 120);
    ui.chart.dataset.scrollKey = "today:19";
    ui.chart.dataset.currentFraction = "0.8";
    ui.mutate();
    assert.ok(Math.abs(ui.chart.scrollLeft - 586.4) < 0.001);
});

test("solar repositions on resize and tomorrow begins at midnight", () => {
    const ui = createChart();
    ui.chart.clientWidth = 600;
    ui.resize();
    assert.equal(ui.chart.scrollLeft, 446);
    ui.chart.dataset.scrollKey = "tomorrow:18";
    ui.chart.dataset.currentFraction = "0";
    ui.mutate();
    assert.equal(ui.chart.scrollLeft, 0);
});

test("a chart appearing after initial loading is positioned once it has a visible plot", () => {
    const ui = createChart({ ready: false });
    assert.equal(ui.chart.scrollLeft, 0);
    ui.makeReady();
    ui.mutate();
    assert.equal(ui.chart.scrollLeft, 546);
});
