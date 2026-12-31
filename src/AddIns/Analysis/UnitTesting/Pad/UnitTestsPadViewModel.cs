using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ICSharpCode.Core;

namespace ICSharpCode.UnitTesting
{
	internal sealed class UnitTestsPadViewModel : INotifyPropertyChanged
	{
		bool isLoading;
		string vsTestNotice;
		int total;
		int passed;
		int failed;
		int skipped;

		public bool IsLoading {
			get => isLoading;
			set => SetField(ref isLoading, value);
		}

		/// <summary>Names the projects whose tests cannot run here, or null.</summary>
		public string VsTestNotice {
			get => vsTestNotice;
			set => SetField(ref vsTestNotice, value);
		}

		public string TotalText => StringParser.Parse("${res:ICSharpCode.UnitTesting.Pad.Total}", new StringTagPair("Count", total.ToString()));
		public string PassedText => passed.ToString();
		public string FailedText => failed.ToString();
		public string SkippedText => skipped.ToString();
		public string NotRunText => Math.Max(0, total - passed - failed - skipped).ToString();

		/// <summary>Incremented by every <see cref="StartRun"/>, so a deferred discovery count can
		/// tell whether a test run has started since it began and must not overwrite it.</summary>
		public int RunVersion { get; private set; }

		public void StartRun(int testCount)
		{
			RunVersion++;
			total = testCount;
			passed = failed = skipped = 0;
			NotifyStatusChanged();
		}

		/// <summary>Another total for the run that <see cref="StartRun"/> began, whose results stay.</summary>
		public void UpdateTotal(int testCount)
		{
			total = testCount;
			NotifyStatusChanged();
		}

		public void RecordResult(TestResult result)
		{
			if (result == null)
				return;

			switch (result.ResultType) {
				case TestResultType.Success:
					passed++;
					break;
				case TestResultType.Failure:
					failed++;
					break;
				case TestResultType.Ignored:
					skipped++;
					break;
			}
			NotifyStatusChanged();
		}

		/// <summary>Shows the texts read from resources again after a UI language switch.</summary>
		public void Relocalize() => OnPropertyChanged(nameof(TotalText));

		void NotifyStatusChanged()
		{
			OnPropertyChanged(nameof(TotalText));
			OnPropertyChanged(nameof(PassedText));
			OnPropertyChanged(nameof(FailedText));
			OnPropertyChanged(nameof(SkippedText));
			OnPropertyChanged(nameof(NotRunText));
		}

		bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
		{
			if (Equals(field, value))
				return false;
			field = value;
			OnPropertyChanged(propertyName);
			return true;
		}

		void OnPropertyChanged(string propertyName) =>
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

		public event PropertyChangedEventHandler PropertyChanged;
	}
}
