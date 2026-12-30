using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.Win32;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using OpenDevelop.Extensibility;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The Properties pad's selected object, whose resource-backed image the IDE replaces. The task ends when the
	/// design host has accepted the changed resource, and fails when it refuses it.</summary>
	interface IAsyncResourceImageEditorHost
	{
		System.Threading.Tasks.Task ReplaceResourceImageAsync(string propertyName, byte[] imageBytes);
		System.Threading.Tasks.Task CreateResourceImageAsync(string propertyName, byte[] imageBytes);
		/// <summary>The images of the project's resources that the property can show.</summary>
		System.Collections.Generic.IReadOnlyList<ProjectImage> ProjectImages(string propertyName);
		/// <summary>Reads the image from the project's resources, or takes it away when the expression is empty.</summary>
		System.Threading.Tasks.Task SetProjectImageAsync(string propertyName, string expression);
	}

	/// <summary>
	/// Provides the explicit IDE-side picker for a resource-backed image property.
	/// The designer host deliberately keeps the corresponding scalar value read-only: only the
	/// parent owns the project resource transaction and can send its resulting snapshot back.
	/// </summary>
	public sealed class ResourceImagePropertyEditor : ITypeEditor
	{
		const long MaxResourceImageBytes = 20L * 1024 * 1024;
		internal const string ReplaceButtonName = "ReplaceResourceImageButton";
		// The DevFlow integration action supplies a temporary file so it can exercise the
		// actual button handler without opening a native modal picker. Normal IDE use never
		// sets this and always follows the OpenFileDialog path below.
		internal static Func<string> TestFileNameSelector;
		internal static Exception TestException;
		/// <summary>The edit that the last click started; it ends when the design host has answered.</summary>
		internal static System.Threading.Tasks.Task LastEdit = System.Threading.Tasks.Task.CompletedTask;
		/// <summary>The menu that the last click opened, for the DevFlow action that chooses in it.</summary>
		internal static ContextMenu LastMenu;
		internal static string FileFilterFor(PropertyItem propertyItem) => FileFilterFor(propertyItem?.PropertyDescriptor);
		static string FileFilterFor(PropertyDescriptor property)
			=> property is IResourceImageProperty { TypeName: "System.Drawing.Icon" }
				? DesignerText.Get("Designer.Images.IconFiles", "Icon files") + "|*.ico|" + DesignerText.Get("Designer.Images.AllFiles", "All files") + "|*.*"
				: DesignerText.Get("SharpDevelop.FileFilter.ImageFiles", "Image files") + "|*.png;*.bmp;*.gif;*.jpg;*.jpeg;*.ico|" + DesignerText.Get("Designer.Images.AllFiles", "All files") + "|*.*";

		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			var panel = new DockPanel { LastChildFill = true };
			var button = new Button {
				Name = ReplaceButtonName,
				Content = "…",
				ToolTip = DesignerText.Get("Designer.Images.Choose", "Choose an image"),
				MinWidth = 22,
				Padding = new Thickness(3, 0, 3, 0)
			};
			button.Click += (_, _) => Choose(button, FindAncestor<PropertyGrid>(button)?.SelectedObject, propertyItem.PropertyDescriptor);
			DockPanel.SetDock(button, Dock.Right);
			panel.Children.Add(button);

			var value = new TextBlock {
				Margin = new Thickness(5, 0, 2, 0),
				TextTrimming = TextTrimming.CharacterEllipsis,
				VerticalAlignment = VerticalAlignment.Center
			};
			BindingOperations.SetBinding(value, TextBlock.TextProperty, new Binding("Value") {
				Source = propertyItem,
				Mode = BindingMode.OneWay
			});
			panel.Children.Add(value);
			return panel;
		}

		/// <summary>Opens a menu with the images of the project's resources, a file, and no image. Without a choice the file dialog opens at once.</summary>
		/// <param name="place">The part of the element below which the menu opens; all of it when empty.</param>
		internal static void Choose(FrameworkElement button, object component, PropertyDescriptor property, Rect? place = null)
		{
			if (TestFileNameSelector != null || component is not IAsyncResourceImageEditorHost host) {
				LastEdit = ReplaceResourceImageAsync(component, property);
				return;
			}
			var menu = CreateMenu(host, property, () => LastEdit = ReplaceResourceImageAsync(component, property));
			if (menu.Items.Count == 1) {
				LastEdit = ReplaceResourceImageAsync(component, property);
				return;
			}
			LastMenu = menu;
			menu.PlacementTarget = button;
			menu.PlacementRectangle = place ?? Rect.Empty;
			menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
			menu.IsOpen = true;
		}

		internal static ContextMenu CreateMenu(IAsyncResourceImageEditorHost host, PropertyDescriptor property, Action fromFile)
		{
			var name = property.Name;
			var resource = property as IResourceImageProperty;
			var menu = new ContextMenu { MaxHeight = 480 };
			foreach (var image in host.ProjectImages(name)) {
				var preview = Preview(image.Bytes);
				var item = new MenuItem {
					// A name can have an underscore, which a header takes for an access key.
					Header = new TextBlock { Text = image.Name }, Icon = preview ?? Damaged(), ToolTip = preview != null ? image.FileName : image.FileName + "\n" + DamagedText, Tag = image.Expression,
					IsChecked = Member(resource?.ResourceKey) == Member(image.Expression) && resource?.ResourceFileName?.EndsWith(image.FileName, StringComparison.OrdinalIgnoreCase) == true
				};
				item.Click += (_, _) => LastEdit = SetProjectImageAsync(host, name, image.Expression);
				menu.Items.Add(item);
			}
			if (menu.Items.Count > 0) menu.Items.Add(new Separator());
			var file = new MenuItem { Header = DesignerText.Get("Designer.Properties.Image.FromFile", "From file...") };
			file.Click += (_, _) => fromFile();
			menu.Items.Add(file);
			if (!String.IsNullOrEmpty(resource?.ResourceFileName)) {
				var none = new MenuItem { Header = DesignerText.Get("Designer.Properties.None", "(none)"), Tag = "" };
				none.Click += (_, _) => LastEdit = SetProjectImageAsync(host, name, "");
				menu.Items.Add(none);
			}
			return menu;

			static string Member(string expression) => expression?.Substring(expression.LastIndexOf('.') + 1) ?? "";
		}

		internal static string DamagedText => DesignerText.Get("Designer.Properties.Image.Damaged", "This image cannot be read. The file may be damaged.");

		/// <summary>In place of the preview. The image can still be chosen: the program may read a format that the preview does not know.</summary>
		static Image Damaged() => new Image { Source = PresentationResourceService.GetBitmapSource("Icons.16x16.Warning"), Width = 16, Height = 16 };

		static Image Preview(byte[] bytes)
		{
			try {
				var source = new System.Windows.Media.Imaging.BitmapImage();
				source.BeginInit();
				source.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
				source.StreamSource = new MemoryStream(bytes);
				source.EndInit();
				return new Image { Source = source, Width = 16, Height = 16, Stretch = Stretch.Uniform };
			} catch (Exception exception) {
				// Each decoder reports a damaged image with exceptions of its own; the other images can still be chosen.
				AddInLog.Log.Debug("Forms designer: no preview of a project image: " + exception.Message);
				return null;
			}
		}

		static async System.Threading.Tasks.Task SetProjectImageAsync(IAsyncResourceImageEditorHost host, string propertyName, string expression)
		{
			try {
				await host.SetProjectImageAsync(propertyName, expression);
			} catch (Exception exception) {
				ReportFailure(exception);
			}
		}

		static async System.Threading.Tasks.Task ReplaceResourceImageAsync(object component, PropertyDescriptor property)
		{
			if (component is not IAsyncResourceImageEditorHost host) {
				ReportFailure(new InvalidOperationException("The resource-image editor is not hosted by a WinForms Properties pad."));
				return;
			}
			try {
				var fileName = TestFileNameSelector?.Invoke();
				if (String.IsNullOrEmpty(fileName)) {
					var dialog = new OpenFileDialog {
						Title = property is IResourceImageProperty { ResourceFileName: { Length: > 0 } } ? DesignerText.Get("Designer.Images.Replace", "Replace resource image") : "",
						Filter = FileFilterFor(property),
						CheckFileExists = true,
						Multiselect = false
					};
					if (dialog.ShowDialog() != true)
						return;
					fileName = dialog.FileName;
				}
				var file = new FileInfo(fileName);
				if (file.Length > MaxResourceImageBytes)
					throw new InvalidOperationException("The replacement image is larger than 20 MiB.");
				if (property is IResourceImageProperty { ResourceFileName: { Length: > 0 } })
					await host.ReplaceResourceImageAsync(property.Name, File.ReadAllBytes(fileName));
				else
					await host.CreateResourceImageAsync(property.Name, File.ReadAllBytes(fileName));
			} catch (OperationCanceledException exception) when (TestFileNameSelector == null) {
				AddInLog.Log.Debug(exception.Message);
			} catch (Exception exception) {
				if (TestFileNameSelector != null) {
					TestException = exception;
					return;
				}
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		static void ReportFailure(Exception exception)
		{
			if (TestFileNameSelector != null) {
				TestException = exception;
				return;
			}
			AddInLog.Log.Error(exception.Message, exception);
			SD.MessageService.ShowError(exception.Message);
		}

		static T FindAncestor<T>(DependencyObject element) where T : class
		{
			for (DependencyObject current = element; current != null; current = GetParent(current)) {
				if (current is T result)
					return result;
			}
			return null;
		}

		static DependencyObject GetParent(DependencyObject element)
		{
			if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
				return VisualTreeHelper.GetParent(element);
			return LogicalTreeHelper.GetParent(element);
		}
	}
}
