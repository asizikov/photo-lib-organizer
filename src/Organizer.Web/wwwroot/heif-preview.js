import { decodeHeif } from "./heif-decoder.js";

for (const canvas of document.querySelectorAll("canvas[data-heif-src]")) {
    const status = canvas.nextElementSibling;
    try {
        const response = await fetch(canvas.dataset.heifSrc, { mode: "same-origin" });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);

        const decoded = await decodeHeif(await response.arrayBuffer());
        canvas.width = decoded.width;
        canvas.height = decoded.height;
        canvas.getContext("2d").putImageData(decoded, 0, 0);
        status.hidden = true;
        canvas.hidden = false;
    } catch (error) {
        console.warn("Could not preview this HEIC/HEIF photo.", error);
        status.textContent = "HEIC/HEIF preview unavailable";
    }
}
