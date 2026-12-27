using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Updates;
using Nexus.Windows.Integration;

namespace Nexus.App.Views;

/// <summary>What is new, and one button that downloads the setup and runs it. The setup closes NaRa and opens the new version.</summary>
public sealed class UpdateDialog
{
    private readonly AppHost _host;
    private readonly UpdateInfo _update;
    private readonly ContentDialog _dialog;
    private readonly TextBlock _status;
    private readonly ProgressBar _bar = new() { Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly HyperlinkButton _page = new() { Content = L.T("Get it from the download page instead"), Padding = new Thickness(0, 4, 0, 4), Visibility = Visibility.Collapsed };
    private readonly CancellationTokenSource _closed = new();

    public UpdateDialog(AppHost host, XamlRoot root, UpdateInfo update)
    {
        (_host, _update) = (host, update);
        _status = Dialogs.Text(host.Updates.CanInstall
            ? L.T("The download is {0}. NaRa then closes and opens again by itself. Your settings and favorites stay.", Megabytes(update.Size))
            : L.T("This copy of NaRa wasn't installed by its setup, so it can't replace itself. Get the new version from the download page."), "NxCaption");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_bar, L.T("Download"));
        _page.Click += (_, _) => _ = host.Updates.OpenDownloadPageAsync();

        var notes = Dialogs.Text(update.Notes.Length > 0 ? update.Notes : L.T("There is no description of this version."));
        notes.FontSize = 13;
        notes.IsTextSelectionEnabled = true;
        notes.Margin = new Thickness(16, 12, 16, 12);
        var card = new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = notes, MaxHeight = 260, IsTabStop = true } };
        var panel = new StackPanel { Spacing = 12, Width = 440, Children = { Dialogs.Text(L.T("What's new"), "NxSection"), card, _status, _bar, _page } };

        _dialog = Dialogs.Create(root, L.T("NaRa {0} is ready", update.Name), panel, host.Updates.CanInstall ? L.T("Update now") : L.T("Open download page"), L.T("Later"));
        _dialog.PrimaryButtonClick += OnPrimary;
        _dialog.Closed += (_, _) => _closed.Cancel();
    }

    public async Task ShowAsync() => await Dialogs.ShowAsync(_dialog);

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!_host.Updates.CanInstall) { _ = _host.Updates.OpenDownloadPageAsync(); return; }
        args.Cancel = true; // stays open and shows how far it is
        _ = UpdateAsync();
    }

    private async Task UpdateAsync()
    {
        var service = _host.Updates.Service;
        try
        {
            Working(L.T("Downloading {0}…", Megabytes(_update.Size)), L.T("Cancel"));
            _bar.Value = 0;
            _bar.IsIndeterminate = false;
            await service.DownloadAsync(_update, new Progress<double>(done => _bar.Value = done), _closed.Token);

            await using var setup = await service.OpenSetupAsync(_update, _closed.Token);
            _closed.Token.ThrowIfCancellationRequested();
            // Much can have begun while it was downloading. From here on nothing does.
            if (_host.Updates.WhyNotNow is { } busy) throw new UpdateException(busy);
            _host.Updates.IsInstalling = true;
            Working(L.T("Installing. NaRa closes in a moment and opens again by itself."), L.T("Hide"));
            _bar.IsIndeterminate = true;
            var code = await SetupRunner.RunAsync(setup, AppContext.BaseDirectory);
            // Normally this is never reached. A setup that says it succeeded gets a moment for its request to quit to arrive.
            if (code == 0) await Task.Delay(TimeSpan.FromSeconds(10));
            if (_host.IsQuitting) return;
            Log.Warn($"The setup ended with {code} and NaRa is still running");
            throw new UpdateException(L.T("The update didn't finish. This is still version {0}, with everything as it was.", _host.Updates.Version));
        }
        catch (OperationCanceledException) { /* the user closed the dialog */ }
        catch (Exception ex)
        {
            if (ex is not UpdateException) Log.Error("Updating", ex);
            Failed(ex as UpdateException ?? new UpdateException(L.T("The update didn't work. NaRa stays as it was.")));
        }
        finally { _host.Updates.IsInstalling = false; }
    }

    private void Working(string text, string close)
    {
        _status.Text = text;
        _bar.Visibility = Visibility.Visible;
        _page.Visibility = Visibility.Collapsed;
        _dialog.IsPrimaryButtonEnabled = false;
        _dialog.CloseButtonText = close;
    }

    private void Failed(UpdateException error)
    {
        if (error.IsOutdated) _host.Updates.Monitor.Forget();
        if (_closed.IsCancellationRequested)
        {
            if (_host.Updates.IsInstalling) _host.Post(new Notice(NoticeKind.Error, error.Message, L.T("Try again"), _host.Updates.Show));
            return;
        }
        _status.Text = error.Message;
        _bar.Visibility = Visibility.Collapsed;
        _page.Visibility = Visibility.Visible;
        _dialog.PrimaryButtonText = error.IsOutdated ? "" : L.T("Try again");
        _dialog.IsPrimaryButtonEnabled = true;
        _dialog.CloseButtonText = L.T("Close");
    }

    private static string Megabytes(long size) => L.T("{0} MB", Math.Max(1, (size + (1 << 19)) >> 20));
}
