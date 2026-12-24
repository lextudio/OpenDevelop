// What the IDE needs from the browser, checked before anything large is downloaded.

const Browsers = 'Use a current Chrome or Edge on a computer.';

/** One sentence on what is missing and what helps, or null. */
export async function missingRequirement() {
	// The shorter side in CSS pixels: phones have less than 500; a small computer screen scaled to 200 % has 540.
	if (Math.min(screen.width, screen.height) < 500)
		return `OpenDevelop needs a larger screen. ${Browsers}`;
	if (!isSecureContext)
		return 'OpenDevelop runs only at an address that starts with https://.';
	if (!navigator.gpu)
		return `This browser has no WebGPU, with which OpenDevelop draws. ${Browsers}`;
	if (!('Suspending' in WebAssembly)) // JavaScript Promise Integration: a dialog waits with it.
		return `This browser cannot run OpenDevelop, because WebAssembly cannot wait in it (JSPI). ${Browsers}`;
	if (!crossOriginIsolated)
		return 'OpenDevelop was opened without the shared memory that it needs. Open it in a tab of its own, not inside another page.';
	if (!await navigator.gpu.requestAdapter().catch(() => null))
		return 'The browser gives OpenDevelop no graphics adapter. Turn on graphics acceleration in the browser\'s settings and restart the browser, or update the graphics driver.';
	return null;
}
