// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Commands;

/// <summary>
/// "Configure Startup Projects": single startup project, or several with a per-project action
/// (Visual Studio "Solution Properties > Startup Project" page).
/// </summary>
internal sealed class StartupProjectsDialog : Window
{
    readonly ISolution solution;
    readonly RadioButton single = new() { Content = "Single startup project", Margin = new Thickness(0, 0, 0, 4) };
    readonly RadioButton multiple = new() { Content = "Multiple startup projects", Margin = new Thickness(0, 8, 0, 4) };
    readonly ComboBox singleProject = new() { Margin = new Thickness(20, 0, 0, 0) };
    readonly List<(IProject Project, ComboBox Action)> rows = new();
    readonly StackPanel grid = new() { Margin = new Thickness(20, 0, 0, 0) };

    public StartupProjectsDialog(ISolution solution)
    {
        this.solution = solution;
        Title = "Configure Startup Projects";
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        var startable = solution.Projects.Where(p => p.IsStartable).ToList();
        singleProject.ItemsSource = startable;
        singleProject.DisplayMemberPath = nameof(IProject.Name);
        singleProject.SelectedItem = solution.StartupProject;

        var current = solution.StartupEntries.ToDictionary(e => e.Project, e => e.Action);
        foreach (var project in startable) {
            var action = new ComboBox { Width = 190, ItemsSource = new[] { "Start", "Start without debugging", "None" } };
            action.SelectedIndex = solution.HasMultipleStartupProjects && current.TryGetValue(project, out var a) ? ToIndex(a) : 2;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
            row.Children.Add(new TextBlock { Text = project.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            grid.Children.Add(row);
            rows.Add((project, action));
        }

        var note = new TextBlock {
            Text = "Every project set to Start is debugged. Hot Reload is available in one of them, the first that supports it.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 6, 0, 0), Opacity = 0.7
        };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        ok.Click += (_, _) => { Apply(); DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(single);
        root.Children.Add(singleProject);
        root.Children.Add(multiple);
        root.Children.Add(grid);
        root.Children.Add(note);
        root.Children.Add(buttons);
        Content = root;

        (solution.HasMultipleStartupProjects ? multiple : single).IsChecked = true;
        single.Checked += (_, _) => UpdateEnabled();
        multiple.Checked += (_, _) => UpdateEnabled();
        UpdateEnabled();
        Owner = Application.Current?.MainWindow;
    }

    void UpdateEnabled()
    {
        singleProject.IsEnabled = single.IsChecked == true;
        grid.IsEnabled = multiple.IsChecked == true;
    }

    static int ToIndex(StartupAction a) => a switch { StartupAction.Start => 0, StartupAction.StartWithoutDebugging => 1, _ => 2 };
    static StartupAction FromIndex(int i) => i switch { 0 => StartupAction.Start, 1 => StartupAction.StartWithoutDebugging, _ => StartupAction.None };

    void Apply()
    {
        if (single.IsChecked == true) {
            if (singleProject.SelectedItem is IProject p)
                solution.StartupProject = p;
        } else {
            solution.SetStartupEntries(rows.Select(r => new StartupEntry(r.Project, FromIndex(r.Action.SelectedIndex))));
        }
    }
}
