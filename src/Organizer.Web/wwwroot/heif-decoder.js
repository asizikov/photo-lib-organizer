let decoderPromise;
let pending = Promise.resolve();

function getDecoder() {
    return decoderPromise ??= new Promise((resolve, reject) => {
        const script = document.createElement("script");
        script.src = "https://cdn.jsdelivr.net/npm/libheif-js@1.23.7/libheif-wasm/libheif-bundle.js";
        script.integrity = "sha384-x9UvWia1cwXQ1bSGV24+ZOT7MoeR/up1MJPAiPzn19qQSowlk92cXyvr1MoeWVSd";
        script.crossOrigin = "anonymous";
        script.referrerPolicy = "no-referrer";
        script.onload = resolve;
        script.onerror = () => reject(new Error("The browser's HEIC/HEIF decoder could not be loaded."));
        document.head.append(script);
    }).then(async () => {
        const module = await (typeof window.libheif === "function" ? window.libheif() : window.libheif);
        return new module.HeifDecoder();
    });
}

export function decodeHeif(bytes, signal) {
    // The decoder releases the previous image context on each decode, so wait for display to finish.
    const task = pending.then(async () => {
        signal?.throwIfAborted();
        const decoder = await getDecoder();
        signal?.throwIfAborted();
        const images = decoder.decode(new Uint8Array(bytes));
        try {
            const image = images[0];
            if (!image) throw new Error("No image in the HEIF file.");

            const width = image.get_width();
            const height = image.get_height();
            if (width < 1 || height < 1 || width > 16384 || height > 16384 || width * height > 64000000) {
                throw new Error("Image dimensions are outside the preview limit.");
            }

            return await new Promise((resolve, reject) =>
                image.display(new ImageData(width, height),
                    result => result ? resolve(result) : reject(new Error("HEIF decoding failed."))));
        } finally {
            for (const image of images) image.free();
        }
    });
    pending = task.then(() => undefined, () => undefined);
    return task;
}
