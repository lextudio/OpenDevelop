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
using System.Globalization;
using System.IO;

using ICSharpCode.Core;
using log4net;
using log4net.Config;

namespace ICSharpCode.SharpDevelop.Logging
{
	sealed class log4netLoggingService : ILoggingService
	{
		ILog log;
		
		public log4netLoggingService()
		{
			// AppDomainSetup.ConfigurationFile doesn't exist in modern .NET (that whole config-file-based
			// AppDomain setup mechanism was removed) - use the entry assembly's own .config file path.
			string configFile = System.Reflection.Assembly.GetEntryAssembly().Location + ".config";
			if (File.Exists(configFile))
				XmlConfigurator.ConfigureAndWatch(new FileInfo(configFile));
			else
				ConfigureDefaultLogging();
			log = LogManager.GetLogger(typeof(log4netLoggingService));
		}

		/// <summary>
		/// Logs to a flushed file as well as the console. The packaged app has no .config, so the
		/// old BasicConfigurator (console only, buffered) meant a startup failure that shut the
		/// process down before the buffer flushed left NO trace - the app "exited during startup
		/// (status 0)" with empty output. The file is written with ImmediateFlush so the last line
		/// before an abrupt shutdown is always on disk.
		/// </summary>
		static void ConfigureDefaultLogging()
		{
			var hierarchy = (log4net.Repository.Hierarchy.Hierarchy)LogManager.GetRepository();
			var layout = new log4net.Layout.PatternLayout("%date [%thread] %-5level %logger - %message%newline%exception");
			layout.ActivateOptions();

			var fileAppender = new log4net.Appender.FileAppender {
				File = Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop.log"),
				AppendToFile = false,
				ImmediateFlush = true,
				Layout = layout
			};
			fileAppender.ActivateOptions();
			var consoleAppender = new log4net.Appender.ConsoleAppender {
				Target = log4net.Appender.ConsoleAppender.ConsoleOut,
				Layout = layout
			};
			consoleAppender.ActivateOptions();

			hierarchy.Root.RemoveAllAppenders();
			hierarchy.Root.AddAppender(fileAppender);
			hierarchy.Root.AddAppender(consoleAppender);
			hierarchy.Root.Level = log4net.Core.Level.Debug;
			hierarchy.Configured = true;
		}
		
		public void Debug(object message)
		{
			log.Debug(message);
		}
		
		public void DebugFormatted(string format, params object[] args)
		{
			log.DebugFormat(CultureInfo.InvariantCulture, format, args);
		}
		
		public void Info(object message)
		{
			log.Info(message);
		}
		
		public void InfoFormatted(string format, params object[] args)
		{
			log.InfoFormat(CultureInfo.InvariantCulture, format, args);
		}
		
		public void Warn(object message)
		{
			log.Warn(message);
		}
		
		public void Warn(object message, Exception exception)
		{
			log.Warn(message, exception);
		}
		
		public void WarnFormatted(string format, params object[] args)
		{
			log.WarnFormat(CultureInfo.InvariantCulture, format, args);
		}
		
		public void Error(object message)
		{
			log.Error(message);
		}
		
		public void Error(object message, Exception exception)
		{
			log.Error(message, exception);
		}
		
		public void ErrorFormatted(string format, params object[] args)
		{
			log.ErrorFormat(CultureInfo.InvariantCulture, format, args);
		}
		
		public void Fatal(object message)
		{
			log.Fatal(message);
		}
		
		public void Fatal(object message, Exception exception)
		{
			log.Fatal(message, exception);
		}
		
		public void FatalFormatted(string format, params object[] args)
		{
			log.FatalFormat(CultureInfo.InvariantCulture, format, args);
		}
		
		public bool IsDebugEnabled {
			get {
				return log.IsDebugEnabled;
			}
		}
		
		public bool IsInfoEnabled {
			get {
				return log.IsInfoEnabled;
			}
		}
		
		public bool IsWarnEnabled {
			get {
				return log.IsWarnEnabled;
			}
		}
		
		public bool IsErrorEnabled {
			get {
				return log.IsErrorEnabled;
			}
		}
		
		public bool IsFatalEnabled {
			get {
				return log.IsFatalEnabled;
			}
		}
	}
}
