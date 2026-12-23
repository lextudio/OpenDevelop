// What the page itself has to say or to ask, above the IDE.

/** Shows a notice, in place of an earlier one with this id. A button is [text, action]; any button also closes the notice. */
export function showNotice(id, text, ...buttons) {
	hideNotice(id);
	let stack = document.getElementById('notices');
	if (!stack) {
		stack = document.createElement('div');
		stack.id = 'notices';
		document.body.append(stack);
	}
	const notice = document.createElement('div');
	notice.id = id;
	notice.append(text, ...buttons.map(([name, action]) => {
		const button = document.createElement('button');
		button.textContent = name;
		button.onclick = () => {
			notice.remove();
			action?.();
		};
		return button;
	}));
	stack.append(notice);
}

export function hideNotice(id) {
	document.getElementById(id)?.remove();
}
