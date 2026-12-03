if ("serviceWorker" in navigator && window.isSecureContext) {
    const workerUrl = new URL("service-worker.js", document.baseURI);
    navigator.serviceWorker.register(workerUrl, { scope: new URL(".", document.baseURI).pathname })
        .catch(error => console.error("Offline support could not be installed.", error));
}
