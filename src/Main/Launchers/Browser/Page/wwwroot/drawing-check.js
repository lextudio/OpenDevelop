// Whether what WebGPU draws can be seen. Some browsers without a working graphics driver give a device and draw, but the canvas stays
// empty and nothing says so. This file is also the worker, as OpenAvalon draws in one.
const SecondsToWait = 5;

/** Draws one color and reads a pixel back, in the page and in a worker. Without an answer the drawing counts as visible. */
export async function isDrawingVisible() {
	const worker = new Worker(import.meta.url, { type: 'module', name: 'drawing check' });
	const inWorker = new Promise(done => {
		worker.onmessage = ({ data }) => done(data);
		worker.onerror = () => done(true); // Its script did not arrive.
	});
	const inTime = check => Promise.race([check, new Promise(done => setTimeout(done, SecondsToWait * 1000, true))]);
	const seen = await Promise.all([inTime(drawPixel()), inTime(inWorker)]);
	worker.terminate();
	if (seen.includes(false))
		console.warn(`[page] what WebGPU draws is ${seen[0] ? '' : 'not '}visible in the page, ${seen[1] ? '' : 'not '}in a worker`);
	return !seen.includes(false);
}

async function drawPixel() {
	let device;
	try {
		const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
		device = await adapter.requestDevice();
		const canvas = new OffscreenCanvas(16, 16), context = canvas.getContext('webgpu');
		context.configure({ device, format: navigator.gpu.getPreferredCanvasFormat(), alphaMode: 'premultiplied' });
		const commands = device.createCommandEncoder();
		const view = context.getCurrentTexture().createView();
		commands.beginRenderPass({ colorAttachments: [{ view, loadOp: 'clear', storeOp: 'store', clearValue: [1, 0, 0, 1] }] }).end();
		device.queue.submit([commands.finish()]);
		const reader = new OffscreenCanvas(16, 16).getContext('2d', { willReadFrequently: true });
		reader.drawImage(canvas, 0, 0); // In the task that drew it: later the canvas is empty.
		const [red, , , alpha] = reader.getImageData(8, 8, 1, 1).data;
		return red > 128 && alpha > 128;
	} catch (e) {
		console.warn('[page] drawing check: ' + e);
		return false;
	} finally {
		device?.destroy();
	}
}

if (globalThis.WorkerGlobalScope)
	postMessage(await drawPixel());
