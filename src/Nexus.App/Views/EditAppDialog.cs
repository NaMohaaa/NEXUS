using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;

namespace Nexus.App.Views;

/// <summary>Everything about one app that the user may override. Empty fields fall back to what was discovered.</summary>
public static class EditAppDialog
{
    public static async Task ShowAsync(AppHost host, AppItem item, XamlRoot root)
    {
        var app = item.App;
        var user = app.User;
        var entry = app.Entry;
        var iconPath = user.IconPath;

        var icon = new Image { Width = 56, Height = 56, Source = item.Icon };
        var pickIcon = new Button { Content = L.T("Change icon…"), CornerRadius = new CornerRadius(8) };
        var resetIcon = new Button { Content = L.T("Use original"), CornerRadius = new CornerRadius(8), IsEnabled = iconPath is not null };
        var noPicture = Dialogs.Text(L.T("There is no picture in that file."), "NxCaption");
        noPicture.Foreground = Theming.Theme.Brush("NxDangerBrush");
        noPicture.Visibility = Visibility.Collapsed;
        // An app without an icon of its own, so that nothing can stand in for the picked file.
        var blank = new AppEntry { Id = "", Name = "", Launch = new(LaunchKind.ShellItem, "") };
        pickIcon.Click += async (_, _) =>
        {
            if (await Pickers.OpenFileAsync(root, ".png", ".ico", ".jpg", ".jpeg", ".exe") is not { } path) return;
            var picked = await host.Icons.GetOrCreateAsync(blank, path);
            noPicture.Visibility = picked is null ? Visibility.Visible : Visibility.Collapsed;
            if (picked is not { } png) return;
            iconPath = path;
            resetIcon.IsEnabled = true;
            icon.Source = new BitmapImage(new Uri(png));
        };
        resetIcon.Click += async (_, _) =>
        {
            noPicture.Visibility = Visibility.Collapsed;
            iconPath = null;
            resetIcon.IsEnabled = false;
            icon.Source = await host.Icons.GetOrCreateAsync(entry) is { } png ? new BitmapImage(new Uri(png)) : null;
        };
        var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        iconRow.Children.Add(icon);
        foreach (var b in new[] { pickIcon, resetIcon }) { b.VerticalAlignment = VerticalAlignment.Center; iconRow.Children.Add(b); }

        var name = new TextBox { Header = L.T("Name"), Text = user.Name ?? "", PlaceholderText = entry.Name, MaxLength = 120 };
        var category = new ComboBox { Header = L.T("Category"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var auto = host.Library.Categories.FirstOrDefault(c => c.Id == entry.AutoCategory)?.Name ?? L.T("Other");
        category.Items.Add(new ComboBoxItem { Content = L.T("Automatic ({0})", auto), Tag = null });
        foreach (var c in host.Library.Categories) category.Items.Add(new ComboBoxItem { Content = c.Name, Tag = c.Id });
        category.SelectedItem = category.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == user.CategoryId) ?? category.Items[0];

        var target = new TextBox { Header = L.T("Program or link"), Text = user.Target ?? "", PlaceholderText = entry.TargetPath ?? entry.Launch.Target };
        var arguments = new TextBox { Header = L.T("Arguments"), Text = user.Arguments ?? "", PlaceholderText = entry.Arguments ?? L.T("None") };
        var folder = new TextBox { Header = L.T("Start in"), Text = user.WorkingDirectory ?? "", PlaceholderText = entry.WorkingDirectory ?? L.T("The program's own folder") };
        var admin = new CheckBox { Content = L.T("Always run as administrator"), IsChecked = user.AlwaysAdmin, IsEnabled = user.AlwaysAdmin || host.Launcher.CanRunAsAdmin(entry) };

        var advanced = new StackPanel { Spacing = 14 };
        foreach (var c in new FrameworkElement[] { target, arguments, folder, admin }) advanced.Children.Add(c);

        var facts = new List<string>();
        void Fact(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) facts.Add(L.T("{0}: {1}", label, value)); }
        Fact(L.T("Publisher"), entry.Publisher);
        Fact(L.T("Version"), entry.Version);
        Fact(L.T("Location"), entry.TargetPath ?? entry.InstallLocation);
        Fact(L.T("Found in"), Describe(entry.Sources));
        Fact(L.T("Opened from NaRa"), user.LaunchCount == 0 ? null : L.N(user.LaunchCount, "once", "{0} times"));
        var info = Dialogs.Text(string.Join("\n", facts), "NxCaption");
        info.IsTextSelectionEnabled = true;

        var panel = new StackPanel { Spacing = 14, Width = 440, Padding = new Thickness(0, 0, 14, 0) };
        foreach (var c in new FrameworkElement[]
                 {
                     iconRow, noPicture, name, category,
                     new Expander { Header = L.T("How it starts"), Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                         IsExpanded = !string.IsNullOrEmpty(user.Target) || !string.IsNullOrEmpty(user.Arguments) || !string.IsNullOrEmpty(user.WorkingDirectory) },
                     info,
                 }) panel.Children.Add(c);

        var dialog = Dialogs.Create(root, item.Name, new ScrollViewer { Content = panel, MaxHeight = 520 }, L.T("Save"));
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        host.Library.SetEdits(item.Id, new AppEdits(name.Text, (string?)((ComboBoxItem)category.SelectedItem).Tag, iconPath, target.Text.Trim().Trim('"'), arguments.Text, folder.Text.Trim().Trim('"'), admin.IsChecked == true));
    }

    public static string Describe(AppSources sources)
    {
        var names = new List<string>();
        foreach (var (flag, text) in SourceNames) if (sources.HasFlag(flag)) names.Add(L.T(text));
        return string.Join(L.T(", "), names);
    }

    public static readonly IReadOnlyList<(AppSources Flag, string Name)> SourceNames =
    [
        (AppSources.AppsFolder, "Windows app list"), (AppSources.StartMenu, "Start menu"), (AppSources.Desktop, "Desktop"), (AppSources.Registry, "Installed programs"),
        (AppSources.AppPaths, "App Paths"), (AppSources.ProgramFolders, "Program folders"), (AppSources.Games, "Game libraries"), (AppSources.Manual, "Added by you"),
    ];
}

/// <summary>Adds a program, file or link that discovery cannot know about.</summary>
public static class AddAppDialog
{
    public static async Task ShowAsync(AppHost host, XamlRoot root)
    {
        var target = new TextBox { Header = L.T("Program, file or link"), PlaceholderText = L.T("{0} or {1}", @"C:\Tools\app.exe", "steam://rungameid/…"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = new Button { Content = L.T("Browse…"), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(8) };
        var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(browse, 1);
        row.Children.Add(target);
        row.Children.Add(browse);
        var name = new TextBox { Header = L.T("Name"), MaxLength = 120 };
        var arguments = new TextBox { Header = L.T("Arguments (optional)") };
        var folder = new TextBox { Header = L.T("Start in (optional)"), PlaceholderText = L.T("The program's own folder") };
        var problem = Dialogs.Text("", "NxCaption");
        problem.Foreground = Theming.Theme.Brush("NxDangerBrush");
        problem.Visibility = Visibility.Collapsed;

        var panel = new StackPanel { Spacing = 14, Width = 440 };
        foreach (var c in new FrameworkElement[] { row, problem, name, arguments, folder }) panel.Children.Add(c);
        var dialog = Dialogs.Create(root, L.T("Add an app"), panel, L.T("Add"));
        dialog.IsPrimaryButtonEnabled = false;

        var nameTyped = false;
        var checks = 0;
        name.TextChanged += (_, _) => { nameTyped = name.FocusState != FocusState.Unfocused; Validate(); };
        target.TextChanged += (_, _) =>
        {
            var path = Clean(target.Text);
            if (!nameTyped && !Nexus.Core.Library.ResolvedApp.LooksLikeUri(path)) name.Text = SafeName(path);
            Validate();
        };
        browse.Click += async (_, _) =>
        {
            if (await Pickers.OpenFileAsync(root, ".exe", ".lnk", ".bat", ".cmd", ".url", ".msc", "*") is { } path) target.Text = path;
        };

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        host.AddManual(name.Text.Trim(), Clean(target.Text), Blank(arguments.Text), Blank(Clean(folder.Text)));

        async void Validate()
        {
            var path = Clean(target.Text);
            var check = ++checks;
            dialog.IsPrimaryButtonEnabled = false;
            // Not on this thread: for a network folder that is not there, Windows needs seconds to say so.
            var exists = Nexus.Core.Library.ResolvedApp.LooksLikeUri(path) || await Task.Run(() => File.Exists(path));
            if (check != checks) return;
            problem.Text = L.T("There is no file at that path.");
            problem.Visibility = path.Length > 0 && !exists ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = exists && name.Text.Trim().Length > 0;
        }

        static string Clean(string s) => Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
        static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        static string SafeName(string p) { try { return Path.GetFileNameWithoutExtension(p); } catch (ArgumentException) { return ""; } }
    }
}
