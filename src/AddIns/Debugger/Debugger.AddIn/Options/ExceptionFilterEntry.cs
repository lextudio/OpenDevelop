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
using System.ComponentModel;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>
	/// Formerly defined in Debugger.Core (ICorDebug engine); moved here since it is a plain DTO
	/// with no dependency on the debugging engine itself.
	/// </summary>
	[Serializable]
	public class ExceptionFilterEntry : INotifyPropertyChanged
	{
		string expression;
		bool isActive;

		public ExceptionFilterEntry()
		{
			this.IsActive = true;
		}

		public ExceptionFilterEntry(string expression)
		{
			this.IsActive = true;
			this.Expression = expression;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		protected virtual void OnPropertyChanged(string propertyName)
		{
			var propertyChanged = PropertyChanged;
			if (propertyChanged != null)
				propertyChanged(this, new PropertyChangedEventArgs(propertyName));
		}

		public string Expression {
			get {
				return expression;
			}
			set {
				if (expression != value) {
					expression = value;
					OnPropertyChanged("Expression");
				}
			}
		}

		string modules;

		/// <summary>The modules the exception has to be thrown in: <c>MyApp.dll</c>, <c>MyApp.*</c>, several separated by commas, or
		/// <c>!System.*</c> to leave modules out. Empty for any module.</summary>
		public string Modules {
			get {
				return modules;
			}
			set {
				if (modules != value) {
					modules = value;
					OnPropertyChanged("Modules");
				}
			}
		}

		public bool IsActive {
			get {
				return isActive;
			}
			set {
				if (isActive != value) {
					isActive = value;
					OnPropertyChanged("IsActive");
				}
			}
		}
	}
}
