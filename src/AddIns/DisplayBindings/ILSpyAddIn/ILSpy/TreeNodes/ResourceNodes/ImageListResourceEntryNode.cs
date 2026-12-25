// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Util;

using OpenDevelop.AssemblyProjects;

namespace ICSharpCode.ILSpy.TreeNodes
{
	// ILSpy made this node from a deserialized ImageListStreamer, and has not reached it since its reader of .resources files no longer
	// deserializes (2018). Here ImageListPictures reads the record itself, without Windows Forms.
	static class ImageListResourceEntryNodeFactory
	{
		public static ILSpyTreeNode CreateNode(string key, object data)
		{
			if (data is not ResourceSerializedObject so)
				return null;
			byte[] record;
			try
			{
				record = so.GetBytes();
			}
			catch (System.Exception ex) when (ex is System.BadImageFormatException or IOException)
			{
				return null;
			}
			return ImageListPictures.Read(record) != null ? new ImageListResourceEntryNode(key, record) : null;
		}
	}

	sealed class ImageListResourceEntryNode : ILSpyTreeNode
	{
		private readonly string key;
		private readonly byte[] record;

		public ImageListResourceEntryNode(string key, byte[] record)
		{
			this.LazyLoading = true;
			this.key = key;
			this.record = record;
		}

		public override object Text {
			get { return key; }
		}

		public override object Icon => Images.ResourceImage;

		protected override void LoadChildren()
		{
			var list = ImageListPictures.Read(record);
			for (int i = 0; i < list.Pixels.Count; i++)
			{
				var encoder = new PngBitmapEncoder();
				encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(list.Width, list.Height, 96, 96, PixelFormats.Bgra32, null, list.Pixels[i], list.Width * 4)));
				using var s = new MemoryStream();
				encoder.Save(s);
				Children.Add(ResourceEntryNode.Create("Image" + i.ToString() + ".png", s.ToArray()));
			}
		}

		public override void Decompile(Language language, ITextOutput output, DecompilationOptions options)
		{
			EnsureLazyChildren();
			language.WriteCommentLine(output, $"{key} = System.Windows.Forms.ImageListStreamer, images: {Children.Count}");
		}
	}
}
