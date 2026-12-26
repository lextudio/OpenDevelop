// .NET draws, and takes up its work, once in each frame of the browser, which has none for a page that nobody sees. A page that another one needs
// goes on with a timer then. The debugger holds the frames back while the program is stopped.
const real = globalThis.requestAnimationFrame.bind(globalThis);
const HiddenFrame = 30;

/** @param isNeeded whether the page has to go on while it is hidden */
export function drawAlsoWhenHidden(isNeeded) {
	const waiting = new Set();
	let isHeld = false;
	const run = call => waiting.delete(call) && call(performance.now());
	const runAll = () => [...waiting].forEach(run);
	const wantsTimer = () => document.hidden && !isHeld && isNeeded();
	globalThis.requestAnimationFrame = call => {
		const own = time => call(time);
		waiting.add(own);
		if (wantsTimer())
			setTimeout(run, HiddenFrame, own);
		else if (!isHeld)
			real(() => isHeld || run(own));
	};
	addEventListener('visibilitychange', () => wantsTimer() && setTimeout(runAll, HiddenFrame));
	return {
		hold(value) {
			isHeld = value;
			if (!value)
				setTimeout(runAll);
		},
		/** One frame, although they are held back. */
		goOn: () => setTimeout(runAll),
	};
}
