using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ICSharpCode.SharpDevelop;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace Hornung.ResourceToolkit.Gui
{
    public class UnusedResourceKeysViewContent : AbstractViewContent, IFilterHost<ResourceItem>
    {
        readonly ICollection<ResourceItem> unusedKeys;
        readonly DockPanel panel;
        readonly ListView listView;
        readonly ToolBar toolBar;

        public override object Control {
            get { return this.panel; }
        }

        public ListView ListView {
            get { return this.listView; }
        }

        public ICollection<ResourceItem> UnusedKeys {
            get { return this.unusedKeys; }
        }

        public UnusedResourceKeysViewContent(ICollection<ResourceItem> unusedKeys)
        {
            AddInLog.Log.Debug("ResourceToolkit: Creating new UnusedResourceKeysViewContent");

            SetLocalizedTitle("${res:Hornung.ResourceToolkit.UnusedResourceKeys.Title}");

            if (unusedKeys == null) {
                throw new ArgumentNullException("unusedKeys");
            }
            this.unusedKeys = unusedKeys;

            this.panel = new DockPanel();

            this.toolBar = new ToolBar();
            this.toolBar.Loaded += ToolBarLoaded;
            DockPanel.SetDock(this.toolBar, Dock.Top);
            this.panel.Children.Add(this.toolBar);

            var gridView = new GridView();
            gridView.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:Global.FileName}"), Width = 60, DisplayMemberBinding = new Binding(nameof(Row.File)) });
            gridView.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:Hornung.ResourceToolkit.Key}"), Width = 140, DisplayMemberBinding = new Binding(nameof(Row.Key)) });
            gridView.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:Hornung.ResourceToolkit.Value}"), Width = 140, DisplayMemberBinding = new Binding(nameof(Row.Value)) });

            this.listView = new ListView {
                View = gridView,
                SelectionMode = SelectionMode.Extended
            };

            this.listView.SizeChanged += (sender, e) => {
                if (this.listView.View is GridView gv && gv.Columns.Count >= 3 && this.listView.ActualWidth > 0) {
                    gv.Columns[0].Width = this.listView.ActualWidth * 0.20;
                    gv.Columns[1].Width = this.listView.ActualWidth * 0.45;
                    gv.Columns[2].Width = this.listView.ActualWidth * 0.30;
                }
            };

            this.listView.Loaded += (sender, e) => this.FillListView();
            this.panel.Children.Add(this.listView);
        }

        void ToolBarLoaded(object sender, RoutedEventArgs e)
        {
            this.toolBar.Loaded -= ToolBarLoaded;
            // The view's own toolbar: a toggle that hides the keys of ICSharpCode.Core's host resources.
            var hideHostResources = new HideHostResourcesFilter();
            var button = new System.Windows.Controls.Primitives.ToggleButton {
                Name = "HideICSharpCodeCoreHostResources",
                Content = StringParser.Parse("${res:Hornung.ResourceToolkit.UnusedResourceKeys.HideICSharpCodeCoreHostResourcesTitle}"),
                ToolTip = StringParser.Parse("${res:Hornung.ResourceToolkit.UnusedResourceKeys.HideICSharpCodeCoreHostResourcesTooltip}"),
                Tag = this,
            };
            button.Click += (s, args) => {
                hideHostResources.Toggle(this);
                button.IsChecked = hideHostResources.IsActive;
            };
            this.toolBar.Items.Add(button);
        }

        public override void Dispose()
        {
            base.Dispose();
        }

        bool fillListViewQueued;

        public void FillListView()
        {
            if (!this.fillListViewQueued) {
                this.fillListViewQueued = true;
                _ = this.listView.Dispatcher.BeginInvoke(new Action(this.FillListViewInternal));
            }
        }

        void FillListViewInternal()
        {
            try
            {
                this.listView.Items.Clear();

                var rows = new List<Row>();
                foreach (ResourceItem entry in this.UnusedKeys)
                {
                    // A key may be gone since the search.
                    if (this.ItemMatchesCurrentFilter(entry)
                        && ResourceFileContentRegistry.GetResourceFileContent(entry.FileName).TryGetValue(entry.Key, out object value))
                    {
                        rows.Add(new Row(entry.FileName, entry.Key, (value ?? "<<null>>").ToString()));
                    }
                }
                foreach (Row row in rows.OrderBy(row => row.File, StringComparer.CurrentCulture).ThenBy(row => row.Key, StringComparer.CurrentCulture))
                {
                    this.listView.Items.Add(row);
                }
            }
            finally
            {
                this.fillListViewQueued = false;
            }
        }

        #region Filter

        readonly List<IFilter<ResourceItem>> filters = new List<IFilter<ResourceItem>>();

        public void RegisterFilter(IFilter<ResourceItem> filter)
        {
            if (filter == null)
            {
                throw new ArgumentNullException("filter");
            }

            if (!this.filters.Contains(filter))
            {
                this.filters.Add(filter);
            }

            this.FillListView();
        }

        public void UnregisterFilter(IFilter<ResourceItem> filter)
        {
            if (filter == null)
            {
                throw new ArgumentNullException("filter");
            }

            this.filters.Remove(filter);
            this.FillListView();
        }

        bool ItemMatchesCurrentFilter(ResourceItem item)
        {
            foreach (IFilter<ResourceItem> filter in this.filters)
            {
                if (!filter.IsMatch(item))
                {
                    return false;
                }
            }
            return true;
        }

        #endregion

        sealed record Row(string FileName, string Key, string Value)
        {
            public string File => Path.GetFileName(FileName);
        }
    }
}
