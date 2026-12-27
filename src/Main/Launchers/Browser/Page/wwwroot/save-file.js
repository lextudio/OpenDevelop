/** Gives the user a file that the IDE made, as a download. For FileDownload.cs, whose memory `content` views only during the call. */
export function saveFile(name, content) {
	const link = document.createElement('a');
	link.href = URL.createObjectURL(new Blob([content.slice()]));
	link.download = name;
	link.click();
	setTimeout(() => URL.revokeObjectURL(link.href), 60_000); // The browser may still ask where to save it.
}
