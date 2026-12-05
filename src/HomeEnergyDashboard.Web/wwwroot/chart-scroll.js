(() => {
    const positioned = new WeakMap();
    const observed = new Set();

    function position(chart, force = false) {
        const key = chart.dataset.scrollKey;
        if (!force && positioned.get(chart) === key) {
            return;
        }
        const plot = [...chart.querySelectorAll("svg[data-plot-left]")]
            .find(svg => svg.getBoundingClientRect().width > 0);
        if (!plot) {
            return;
        }
        const fraction = Number(chart.dataset.currentFraction);
        if (!Number.isFinite(fraction)) {
            throw new Error("Invalid chart time position.");
        }
        const scale = plot.getBoundingClientRect().width / plot.viewBox.baseVal.width;
        const currentX = (Number(plot.dataset.plotLeft) +
            Math.min(1, Math.max(0, fraction)) * Number(plot.dataset.plotWidth)) * scale;
        chart.scrollLeft = fraction <= 0 ? 0 : Math.max(0, currentX - chart.clientWidth / 3);
        positioned.set(chart, key);
    }

    const resize = new ResizeObserver(entries => {
        for (const entry of entries) {
            position(entry.target, true);
        }
    });

    function update() {
        for (const chart of observed) {
            if (!chart.isConnected) {
                resize.unobserve(chart);
                observed.delete(chart);
            }
        }
        for (const chart of document.querySelectorAll("[data-scroll-key]")) {
            if (!observed.has(chart)) {
                resize.observe(chart);
                observed.add(chart);
            }
            position(chart);
        }
    }

    let queued = false;
    const mutations = new MutationObserver(() => {
        if (!queued) {
            queued = true;
            requestAnimationFrame(() => {
                queued = false;
                update();
            });
        }
    });
    mutations.observe(document.body, {
        childList: true,
        subtree: true,
        attributes: true,
        attributeFilter: ["data-scroll-key"]
    });
    update();
})();
