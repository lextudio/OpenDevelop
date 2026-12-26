// A program with windows runs in a tab of its own (program.html). For build.js this is like the worker of a console program.

/** As in Port/RunMessage.cs. */
const Ready = 0;
/** A browser opens a tab only soon after a click or a key, and does not say whether it did. */
const TimeToOpen = 2500;

export class ProgramTab {
	onmessage = null;
	#name;
	#isReady = false;

	/** @param blocked called when no tab has opened, with the address for a link that the user can click */
	constructor(name, blocked) {
		this.#name = name;
		const id = crypto.randomUUID();
		const address = new URL(`program.html#${id}`, import.meta.url).href;
		this.channel = new BroadcastChannel(id);
		this.channel.onmessage = ({ data }) => {
			if (data.kind === Ready) {
				if (this.#isReady)
					return; // Loaded again: a program starts once.
				this.#isReady = true;
				clearTimeout(this.timer);
			}
			this.onmessage?.({ data });
		};
		this.timer = setTimeout(() => blocked(address), TimeToOpen);
		open(address, '_blank', 'noopener'); // Without a connection to this page, so that it gets a thread of its own.
	}

	/** A run, with its files. A channel copies them. */
	postMessage(message) {
		if (message.files)
			this.channel.postMessage({ ...message, name: this.#name });
	}

	terminate() {
		clearTimeout(this.timer);
		this.onmessage = null;
		this.channel.postMessage({ stop: true });
		this.channel.close();
	}
}
