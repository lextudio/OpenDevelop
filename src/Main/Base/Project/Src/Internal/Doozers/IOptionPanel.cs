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

using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop
{
	public interface IOptionPanel
	{
		/// <summary>
		/// Gets/sets the owner (the context object used when building the option panels
		/// from the addin-tree). This is null for IDE options or the IProject instance for project options.
		/// </summary>
		object Owner { get; set; }
		
		object Control {
			get;
		}
		
		void LoadOptions();
		bool SaveOptions();
	}

	/// <summary>
	/// Optional extension for option panels whose data can be loaded without blocking the UI
	/// thread. Implementations must marshal UI updates back to the captured synchronization
	/// context after awaited background work.
	/// </summary>
	public interface IAsyncOptionPanel : IOptionPanel
	{
		Task LoadOptionsAsync(CancellationToken cancellationToken);
	}

	/// <summary>
	/// Optional extension for option panels that store their options without blocking the UI thread. Called and awaited
	/// on the UI thread instead of <see cref="IOptionPanel.SaveOptions"/>, with the same meaning of the result.
	/// </summary>
	public interface IAsyncSaveOptionPanel : IOptionPanel
	{
		Task<bool> SaveOptionsAsync();
	}
}
