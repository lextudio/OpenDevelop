// Pictures of the page as pixels, for what only a user's eyes would tell. Reads the PNG files that browsers write.
import { inflateSync } from 'node:zlib';

export class Picture {
	constructor(png) {
		const parts = [];
		for (let at = 8; at < png.length;) {
			const length = png.readUInt32BE(at), type = png.toString('latin1', at + 4, at + 8), data = png.subarray(at + 8, at + 8 + length);
			if (type === 'IHDR') {
				[this.width, this.height] = [data.readUInt32BE(0), data.readUInt32BE(4)];
				this.channels = { 2: 3, 6: 4 }[data[9]];
				if (data[8] !== 8 || !this.channels || data[12] !== 0)
					throw new Error('A PNG file of another kind.');
			} else if (type === 'IDAT')
				parts.push(data);
			at += length + 12;
		}
		this.bytes = unfilter(inflateSync(Buffer.concat(parts)), this.width * this.channels, this.height, this.channels);
	}

	/** Number of pixels for which `is(red, green, blue)`. */
	count(is) {
		let found = 0;
		for (let at = 0; at < this.bytes.length; at += this.channels)
			if (is(this.bytes[at], this.bytes[at + 1], this.bytes[at + 2]))
				found++;
		return found;
	}

	/** Red, green and blue of a pixel. */
	color(x, y) {
		const at = (Math.round(y) * this.width + Math.round(x)) * this.channels;
		return [...this.bytes.subarray(at, at + 3)];
	}

	/** Whether one color fills it, but for a few pixels. */
	isEmpty() {
		const counts = new Map();
		for (let at = 0; at < this.bytes.length; at += this.channels) {
			const color = this.bytes.readUIntBE(at, 3);
			counts.set(color, (counts.get(color) ?? 0) + 1);
		}
		return Math.max(...counts.values()) > 0.98 * this.width * this.height;
	}

	/** The part of the pixels, 0 to 1, that are clearly another color in the other picture. */
	difference(other) {
		if (other.bytes.length !== this.bytes.length)
			return 1;
		let changed = 0;
		for (let at = 0; at < this.bytes.length; at += this.channels)
			if (Math.abs(this.bytes[at] - other.bytes[at]) + Math.abs(this.bytes[at + 1] - other.bytes[at + 1]) + Math.abs(this.bytes[at + 2] - other.bytes[at + 2]) > 30)
				changed++;
		return changed / (this.width * this.height);
	}
}

/** Each row begins with the number of the filter that its bytes went through. */
function unfilter(data, rowLength, rows, step) {
	const result = Buffer.alloc(rowLength * rows);
	for (let row = 0; row < rows; row++) {
		const filter = data[row * (rowLength + 1)], from = row * (rowLength + 1) + 1, to = row * rowLength;
		for (let i = 0; i < rowLength; i++) {
			const left = i < step ? 0 : result[to + i - step], up = row === 0 ? 0 : result[to + i - rowLength];
			const upLeft = i < step || row === 0 ? 0 : result[to + i - rowLength - step];
			result[to + i] = data[from + i] + (filter === 0 ? 0 : filter === 1 ? left : filter === 2 ? up : filter === 3 ? (left + up) >> 1 : paeth(left, up, upLeft));
		}
	}
	return result;
}

function paeth(left, up, upLeft) {
	const guess = left + up - upLeft, a = Math.abs(guess - left), b = Math.abs(guess - up), c = Math.abs(guess - upLeft);
	return a <= b && a <= c ? left : b <= c ? up : upLeft;
}
