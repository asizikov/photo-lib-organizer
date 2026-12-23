import { decodeHeif } from "./heif-decoder.js";

(() => {
    const status = document.querySelector("#map-status");
    if (!window.L) {
        status.textContent = "The map library could not be loaded. Check your internet connection.";
        return;
    }

    const latitudeLimit = 85.05112878;
    const world = L.latLngBounds([-latitudeLimit, -180], [latitudeLimit, 180]);
    const maxZoom = 19;
    const previewZoom = 13;
    const previewLimit = 8;
    const previewSize = [64, 52];
    const map = L.map("photo-map", { maxBounds: world, maxBoundsViscosity: 1, maxZoom, trackResize: false });
    const markers = L.layerGroup().addTo(map);
    const tiles = L.tileLayer("https://tile.openstreetmap.org/{z}/{x}/{y}.png", {
        attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>',
        noWrap: true,
        maxZoom
    }).addTo(map);
    const tileWarning = document.querySelector("#map-tile-warning");
    tiles.once("tileerror", () => { tileWarning.hidden = false; });

    const files = document.querySelector("#map-files");
    const fileHeading = document.querySelector("#map-files-heading");
    const fileStatus = document.querySelector("#map-file-status");
    const fileList = document.querySelector("#map-file-list");
    const previous = document.querySelector("#map-files-previous");
    const next = document.querySelector("#map-files-next");
    let clusterRequest;
    let fileRequest;
    let galleryOpener;
    let thumbnailQueue = Promise.resolve();

    function closeGallery(restoreFocus = false) {
        fileRequest?.abort();
        files.hidden = true;
        fileList.replaceChildren();
        const opener = galleryOpener;
        galleryOpener = undefined;
        if (restoreFocus && opener?.isConnected) opener.focus({ preventScroll: true });
    }

    document.querySelector("#map-files-close").addEventListener("click", () => closeGallery(true));
    files.addEventListener("keydown", event => {
        if (event.key !== "Escape") return;
        event.preventDefault();
        closeGallery(true);
    });

    async function getJson(route, params, signal) {
        const response = await fetch(`${route}?${params}`, { signal });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        return response.json();
    }

    function queueThumbnail(canvas, id, signal, placeholder) {
        thumbnailQueue = thumbnailQueue.then(async () => {
            if (signal.aborted || !canvas.isConnected) return;
            try {
                const response = await fetch(`/photos/${id}/preview`, { mode: "same-origin", signal });
                if (!response.ok) throw new Error(`HTTP ${response.status}`);
                const type = response.headers.get("Content-Type");
                const source = type === "image/heic" || type === "image/heif"
                    ? await decodeHeif(await response.arrayBuffer(), signal)
                    : await response.blob();
                if (signal.aborted) return;

                const image = await createImageBitmap(source);
                try {
                    if (signal.aborted || !canvas.isConnected) return;
                    const scale = Math.min(1, 320 / Math.max(image.width, image.height));
                    canvas.width = Math.max(1, Math.round(image.width * scale));
                    canvas.height = Math.max(1, Math.round(image.height * scale));
                    canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);
                    canvas.hidden = false;
                    if (placeholder) placeholder.hidden = true;
                } finally {
                    image.close();
                }
            } catch (error) {
                if (signal.aborted) return;
                console.warn("Could not load a map photo preview.", error);
                if (placeholder) placeholder.textContent = "Preview unavailable";
            }
        });
    }

    function renderFiles(items, signal) {
        const observer = new IntersectionObserver(entries => {
            for (const { isIntersecting, target } of entries) {
                if (!isIntersecting) continue;
                observer.unobserve(target);
                queueThumbnail(target.firstElementChild, target.dataset.previewId, signal, target.lastElementChild);
            }
        }, { root: fileList, rootMargin: "100px" });
        signal.addEventListener("abort", () => observer.disconnect(), { once: true });

        for (const file of items) {
            const item = document.createElement("li");
            const preview = document.createElement("div");
            preview.className = "map-file-preview";
            const placeholder = document.createElement("span");
            placeholder.textContent = file.previewId ? "Loading preview…" : "Preview unavailable";
            if (file.previewId) {
                const canvas = document.createElement("canvas");
                canvas.hidden = true;
                canvas.setAttribute("role", "img");
                canvas.setAttribute("aria-label", file.name);
                preview.dataset.previewId = file.previewId;
                preview.append(canvas);
                observer.observe(preview);
            }

            preview.append(placeholder);
            const name = document.createElement("strong");
            name.textContent = file.name;
            const date = document.createElement("small");
            date.textContent = `Date taken: ${file.photoTaken?.slice(0, 10) ?? "Unknown"}`;
            const location = document.createElement("small");
            location.textContent = `Location: ${file.location?.trim() || "Unknown"}`;
            const path = document.createElement("small");
            path.textContent = file.path;
            item.append(preview, name, date, location, path);
            fileList.append(item);
        }
    }

    async function loadFiles(viewport, cluster, page) {
        fileRequest?.abort();
        const request = fileRequest = new AbortController();
        files.hidden = false;
        fileList.replaceChildren();
        previous.hidden = next.hidden = true;
        fileStatus.textContent = "Loading files…";
        fileHeading.focus({ preventScroll: true });
        try {
            const params = new URLSearchParams(viewport);
            params.set("x", cluster.x);
            params.set("y", cluster.y);
            params.set("page", page);
            const result = await getJson("/api/map/files", params, request.signal);
            if (request.signal.aborted) return;
            renderFiles(result.items, request.signal);
            fileStatus.textContent = result.items.length
                ? `${cluster.count.toLocaleString()} files in this map area · Page ${page}`
                : "No files remain in this selection.";
            previous.hidden = page === 1;
            next.hidden = !result.hasNext;
            previous.onclick = () => loadFiles(viewport, cluster, page - 1);
            next.onclick = () => loadFiles(viewport, cluster, page + 1);
        } catch (error) {
            if (!request.signal.aborted) {
                fileStatus.textContent = `Files could not be loaded (${error.message}).`;
            }
        }
    }

    function previewPins(clusters) {
        const center = map.getSize().divideBy(2);
        const candidates = clusters.filter(cluster => cluster.previewId)
            .map(cluster => ({ cluster, point: map.latLngToContainerPoint([cluster.latitude, cluster.longitude]) }))
            .sort((a, b) => a.point.distanceTo(center) - b.point.distanceTo(center));
        const chosen = [];
        for (const candidate of candidates) {
            if (chosen.some(({ point }) => Math.abs(candidate.point.x - point.x) < previewSize[0] &&
                Math.abs(candidate.point.y - point.y) < previewSize[1])) continue;
            chosen.push(candidate);
            if (chosen.length === previewLimit) break;
        }
        return new Set(chosen.map(({ cluster }) => cluster));
    }

    async function loadClusters() {
        clusterRequest?.abort();
        closeGallery();
        const request = clusterRequest = new AbortController();
        markers.clearLayers();
        const bounds = map.getBounds();
        const viewport = new URLSearchParams({
            south: Math.max(-latitudeLimit, bounds.getSouth()),
            west: Math.max(-180, bounds.getWest()),
            north: Math.min(latitudeLimit, bounds.getNorth()),
            east: Math.min(180, bounds.getEast())
        });
        status.textContent = "Loading photo locations…";

        try {
            const params = new URLSearchParams(viewport);
            const zoom = map.getZoom();
            if (zoom >= previewZoom) params.set("previews", "true");
            const clusters = await getJson("/api/map/clusters", params, request.signal);
            if (request.signal.aborted) return;
            const pins = previewPins(clusters);
            let total = 0;
            for (const cluster of clusters) {
                total += cluster.count;
                const center = [cluster.latitude, cluster.longitude];
                const showPreview = pins.has(cluster);
                const canBrowse = showPreview || cluster.count === 1 || zoom === maxZoom;
                const title = `${cluster.count.toLocaleString()} ${cluster.count === 1 ? "file" : "files"}: ${canBrowse ? "browse" : "zoom in"}`;
                const label = document.createElement("span");
                label.className = "cluster-label";
                label.textContent = cluster.count.toLocaleString();
                const content = document.createElement("div");
                let canvas;
                if (showPreview) {
                    canvas = document.createElement("canvas");
                    canvas.hidden = true;
                    canvas.setAttribute("aria-hidden", "true");
                    content.append(canvas);
                }
                content.append(label);
                const marker = L.marker(center, {
                    icon: L.divIcon({
                        className: showPreview ? "cluster cluster--preview" : "cluster",
                        html: content,
                        iconSize: showPreview ? previewSize : [44, 36]
                    }),
                    title,
                    riseOnHover: true
                });
                marker.on("click", () => {
                    if (canBrowse) {
                        galleryOpener = marker.getElement();
                        loadFiles(viewport, cluster, 1);
                    } else {
                        map.setView(center, Math.min(maxZoom, zoom + 2));
                    }
                });
                marker.addTo(markers);
                marker.getElement().setAttribute("aria-label", title);
                if (canvas) queueThumbnail(canvas, cluster.previewId, request.signal);
            }
            status.textContent = total
                ? `${total.toLocaleString()} geotagged files in view`
                : "No geotagged files in this area.";
        } catch (error) {
            if (!request.signal.aborted) status.textContent = `Photo locations could not be loaded (${error.message}).`;
        }
    }

    map.fitWorld();
    map.on("moveend", loadClusters);
    new ResizeObserver(() => map.invalidateSize({ debounceMoveend: true })).observe(map.getContainer());
    loadClusters();
})();
