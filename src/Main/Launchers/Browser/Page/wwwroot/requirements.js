// What the IDE needs from the browser, checked before anything large is downloaded.
import { texts } from './start-texts.js';

/** One sentence on what is missing and what helps, or null. */
export async function missingRequirement() {
	// The shorter side in CSS pixels: phones have less than 500; a small computer screen scaled to 200 % has 540.
	if (Math.min(screen.width, screen.height) < 500)
		return texts.screen;
	if (!isSecureContext)
		return texts.address;
	if (!navigator.gpu)
		return texts.webGpu;
	if (!('Suspending' in WebAssembly)) // JavaScript Promise Integration: a dialog waits with it.
		return texts.waiting;
	if (!crossOriginIsolated)
		return texts.memory;
	const device = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' }).then(adapter => adapter?.requestDevice()).catch(() => null);
	device?.destroy(); // OpenAvalon asks for its own.
	return device ? null : texts.adapter;
}
