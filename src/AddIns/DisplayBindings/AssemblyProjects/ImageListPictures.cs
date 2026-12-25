#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Formats.Nrbf;
using System.IO;
using System.Runtime.Serialization;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The pictures of a Windows Forms ImageList in a .resources file. The entry is a BinaryFormatter record, which is only read here,
	/// never deserialized: the assembly can come from anywhere.
	/// </summary>
	/// <param name="Pixels">For each picture its rows from the top, 4 bytes a pixel: blue, green, red, alpha.</param>
	sealed record ImageListPictures(int Width, int Height, IReadOnlyList<byte[]> Pixels)
	{
		const int HeaderSize = 28;
		/// <summary>Far more than any image list has: 256 pictures of 256 x 256.</summary>
		const int MaxPixels = 256 * 256 * 256;
		const int MaxBytes = MaxPixels * 4 + 0x10000;

		/// <summary>The pictures, or null when this is no image list or the data is damaged.</summary>
		public static ImageListPictures? Read(byte[] record)
		{
			try {
				using var stream = new MemoryStream(record, writable: false);
				if (!NrbfDecoder.StartsWithPayloadHeader(stream)
					|| NrbfDecoder.Decode(stream) is not ClassRecord { TypeName.FullName: "System.Windows.Forms.ImageListStreamer" } streamer
					|| !streamer.HasMember("Data") || streamer.GetArrayRecord("Data") is not SZArrayRecord<byte> data)
					return null;
				return ReadList(Expand(data.GetArray()));
			} catch (Exception ex) when (ex is IOException or SerializationException or InvalidDataException or NotSupportedException or ArgumentException
				or InvalidOperationException or OverflowException or KeyNotFoundException or InvalidCastException or BadImageFormatException) {
				return null;
			}
		}

		/// <summary>Undoes the run-length code: after "MSFt" pairs of a count and the byte that is repeated.</summary>
		static byte[] Expand(byte[] data)
		{
			if (!data.AsSpan().StartsWith("MSFt"u8))
				return data;
			var length = 0L;
			for (var i = 4; i + 1 < data.Length; i += 2)
				length += data[i];
			if (length > MaxBytes)
				throw new InvalidDataException();
			var result = new byte[length];
			var at = 0;
			for (var i = 4; i + 1 < data.Length; i += 2) {
				result.AsSpan(at, data[i]).Fill(data[i + 1]);
				at += data[i];
			}
			return result;
		}

		/// <summary>
		/// What ImageList_Write of the common controls writes: the header ILHEAD, a bitmap file with the pictures in rows of four and, with a flag
		/// in the header, a black and white one with the mask.
		/// </summary>
		static ImageListPictures? ReadList(ReadOnlySpan<byte> data)
		{
			if (data.Length < HeaderSize || !data.StartsWith("IL"u8) || Word(data, 2) != 0x0101)
				return null;
			int count = Word(data, 4), width = Word(data, 10), height = Word(data, 12);
			var hasMask = (Word(data, 18) & 1) != 0;
			var rest = data[HeaderSize..];
			var colors = Strip.Read(ref rest);
			var mask = hasMask ? Strip.Read(ref rest) : default;
			var rows = (count + 3) / 4;
			if (count == 0 || width == 0 || height == 0 || !colors.Holds(4 * width, (long)rows * height) || hasMask && !mask.Holds(4 * width, (long)rows * height))
				return null;

			var pictures = new List<byte[]>(count);
			for (var i = 0; i < count; i++) {
				int left = i % 4 * width, top = i / 4 * height;
				var pixels = new byte[width * height * 4];
				var hasAlpha = false;
				for (var y = 0; y < height; y++) {
					for (var x = 0; x < width; x++) {
						var pixel = colors.Pixel(left + x, top + y);
						hasAlpha |= pixel >> 24 != 0;
						BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan((y * width + x) * 4), pixel);
					}
				}
				// Only pictures of 32 bit have an alpha channel, and not all of them use it. The mask is for the others: white is transparent.
				if (!hasAlpha) {
					for (var y = 0; y < height; y++) {
						for (var x = 0; x < width; x++)
							pixels[(y * width + x) * 4 + 3] = hasMask && (mask.Pixel(left + x, top + y) & 0xFF) != 0 ? (byte)0 : (byte)0xFF;
					}
				}
				pictures.Add(pixels);
			}
			return new(width, height, pictures);
		}

		static int Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
		static int Long(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

		/// <summary>An uncompressed bitmap file.</summary>
		readonly ref struct Strip
		{
			int Width { get; init; }
			int Height { get; init; }
			int Bits { get; init; }
			bool FromTop { get; init; }
			ReadOnlySpan<byte> Palette { get; init; }
			ReadOnlySpan<byte> Data { get; init; }

			int Stride => (Width * Bits + 31) / 32 * 4;

			public bool Holds(long width, long height) => Width >= width && Height >= height;

			/// <summary>Reads the bitmap at the start of <paramref name="rest"/> and moves behind it. The file size in its header is that of the headers only.</summary>
			public static Strip Read(ref ReadOnlySpan<byte> rest)
			{
				const int FileHeader = 14, InfoHeader = 40;
				if (rest.Length < FileHeader + InfoHeader || !rest.StartsWith("BM"u8))
					throw new InvalidDataException();
				int offset = Long(rest, 10), info = Long(rest, 14), width = Long(rest, 18), height = Long(rest, 22), bits = Word(rest, 28), compression = Long(rest, 30);
				if (info < InfoHeader || offset - FileHeader < info || offset > rest.Length || compression != 0 || width <= 0 || height is 0 or int.MinValue
					|| (long)width * Math.Abs(height) > MaxPixels || bits is not (1 or 4 or 8 or 16 or 24 or 32))
					throw new InvalidDataException();
				var strip = new Strip {
					Width = width, Height = Math.Abs(height), Bits = bits, FromTop = height < 0,
					Palette = bits <= 8 ? rest[(FileHeader + info)..offset] : default,
					Data = rest[offset..],
				};
				var length = (long)strip.Stride * strip.Height;
				if (length > strip.Data.Length)
					throw new InvalidDataException();
				rest = rest[(offset + (int)length)..];
				return strip with { Data = strip.Data[..(int)length] };
			}

			/// <summary>The color as 0xAARRGGBB; the alpha is 0 unless the bitmap has 32 bit.</summary>
			public uint Pixel(int x, int y)
			{
				var row = Data.Slice((FromTop ? y : Height - 1 - y) * Stride, Stride);
				switch (Bits) {
					case 32:
						return BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
					case 24:
						return (uint)(row[x * 3] | row[x * 3 + 1] << 8 | row[x * 3 + 2] << 16);
					case 16:
						var color = Word(row, x * 2);
						return (uint)(Widen(color) | Widen(color >> 5) << 8 | Widen(color >> 10) << 16);
					default:
						var index = row[x * Bits / 8] >> 8 - Bits - x * Bits % 8 & (1 << Bits) - 1;
						// An index without a color is black, as in Windows.
						return index * 4 + 4 <= Palette.Length ? BinaryPrimitives.ReadUInt32LittleEndian(Palette[(index * 4)..]) & 0xFFFFFF : 0;
				}
				static int Widen(int fiveBits) => (fiveBits & 31) * 255 / 31;
			}
		}
	}
}
