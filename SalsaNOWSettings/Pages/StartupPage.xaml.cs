using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SalsaNOWSettings.Helpers;
using Windows.System;

namespace SalsaNOWSettings.Pages;

public sealed partial class StartupPage : Page
{
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _ready;
    private bool _pickingJumpIntoAction;
    private bool _jumpIntoActionFromUser;

    public StartupPage()
    {
        InitializeComponent();
        _saveTimer.Tick += SaveTimer_Tick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ContentColumn.Width = Math.Clamp(e.NewSize.Width - 96, 360, 800);
    }

    private void Apps_Click(object sender, RoutedEventArgs e) =>
        SettingsNavigation.Go("apps");

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SteamSilentSwitch.IsOn = SalsaNOWConfig.Current.SteamSilentLaunch == true;
        SteamInputSwitch.IsOn = SalsaNOWConfig.Current.SteamInput == true;
        SalsaSteamSwitch.IsOn = SalsaNOWConfig.Current.SalsaSteam == true;
        ApplyJumpIntoActionSwitch();
        ShowJumpIntoAction();
        var enabled = StartupBatchSettings.IsEnabled();
        EnabledSwitch.IsOn = enabled;
        if (enabled)
        {
            var script = StartupBatchSettings.Read();
            StartupBatchSettings.TrySave(script, out _);
            ShowEditor(script);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyJumpIntoActionSwitch();
            _ready = IsLoaded;
        });
    }

    private void SteamSilentSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        SalsaNOWConfig.Update(data => data.SteamSilentLaunch = SteamSilentSwitch.IsOn ? true : null);
    }

    private void SalsaSteamSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        SalsaNOWConfig.Update(data => data.SalsaSteam = SalsaSteamSwitch.IsOn ? true : null);
    }

    private void JumpIntoActionSwitch_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        _jumpIntoActionFromUser = true;

    private void JumpIntoActionSwitch_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            _jumpIntoActionFromUser = true;
        }
    }

    private void JumpIntoActionSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        if (!_jumpIntoActionFromUser)
        {
            ApplyJumpIntoActionSwitch();
            return;
        }

        _jumpIntoActionFromUser = false;
        var on = JumpIntoActionSwitch.IsOn;
        SalsaNOWConfig.Update(data => data.JumpIntoAction = on ? true : false);
    }

    private void ApplyJumpIntoActionSwitch()
    {
        var on = SalsaNOWConfig.Current.JumpIntoAction == true;
        if (JumpIntoActionSwitch.IsOn == on)
        {
            return;
        }

        var restore = _ready;
        _ready = false;
        JumpIntoActionSwitch.IsOn = on;
        _ready = restore;
    }

    private void JumpIntoActionKindBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || JumpIntoActionKindBox.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        var steam = string.Equals(tag, "steam", StringComparison.OrdinalIgnoreCase);
        if (steam == IsSteam(SalsaNOWConfig.Current))
        {
            return;
        }

        SalsaNOWConfig.Update(data => data.JumpIntoActionKind = steam ? "steam" : "exe");
        ShowJumpIntoAction();
    }

    private async void JumpIntoActionPath_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        await PickJumpIntoActionAsync();
    }

    private async void JumpIntoActionSteam_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        await PickSteamGameAsync();
    }

    private async Task PickJumpIntoActionAsync()
    {
        if (_pickingJumpIntoAction)
        {
            return;
        }

        _pickingJumpIntoAction = true;
        try
        {
            var path = await FileExplorerPicker.PickFileAsync(
                [".exe", ".lnk", ".url"],
                "Choose a program or shortcut",
                JumpIntoActionStartFolder());
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            SalsaNOWConfig.Update(data =>
            {
                data.JumpIntoActionKind = "exe";
                data.JumpIntoActionPath = path;
            });
            ShowJumpIntoAction();
        }
        finally
        {
            _pickingJumpIntoAction = false;
        }
    }

    private async Task PickSteamGameAsync()
    {
        if (_pickingJumpIntoAction)
        {
            return;
        }

        _pickingJumpIntoAction = true;
        try
        {
            var chosen = await ShowSteamGameDialogAsync();
            if (chosen is null)
            {
                return;
            }

            SalsaNOWConfig.Update(data =>
            {
                data.JumpIntoActionKind = "steam";
                data.JumpIntoActionSteamId = chosen.AppId;
                data.JumpIntoActionSteamName = SteamGameName(chosen);
                data.JumpIntoActionSteamRun = chosen.RunUrl;
            });
            ShowJumpIntoAction();
        }
        finally
        {
            _pickingJumpIntoAction = false;
        }
    }

    private async Task<SteamGame?> ShowSteamGameDialogAsync()
    {
        var search = new TextBox { PlaceholderText = "Search Steam" };
        var status = new TextBlock
        {
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Text = "Type a game name. SalsaNOW starts it with steam://run.",
            TextWrapping = TextWrapping.Wrap
        };
        var list = new ListView
        {
            Height = 300,
            SelectionMode = ListViewSelectionMode.Single
        };
        if (Resources["SteamGameTemplate"] is DataTemplate template)
        {
            list.ItemTemplate = template;
        }
        else
        {
            list.DisplayMemberPath = nameof(SteamGame.Name);
        }

        var panel = new StackPanel { Spacing = 8, MinWidth = 420 };
        panel.Children.Add(search);
        panel.Children.Add(status);
        panel.Children.Add(list);

        var dialog = new ContentDialog
        {
            Title = "Choose a Steam game",
            Content = panel,
            PrimaryButtonText = "Select",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            XamlRoot = XamlRoot
        };

        SteamGame? chosen = null;
        SteamGame? pinned = null;
        var generation = 0;
        CancellationTokenSource? searchCts = null;
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        void ShowStatus(string text)
        {
            status.Text = text;
            status.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        debounce.Tick += async (_, _) =>
        {
            debounce.Stop();
            var query = search.Text.Trim();
            var current = ++generation;
            searchCts?.Cancel();
            searchCts = new CancellationTokenSource();
            var token = searchCts.Token;
            pinned = null;
            dialog.IsPrimaryButtonEnabled = false;
            list.ItemsSource = null;

            if (query.Length < 2 && !SteamGames.IsAppId(query))
            {
                ShowStatus("Type a game name. SalsaNOW starts it with steam://run.");
                return;
            }

            ShowStatus("Searching Steam…");
            try
            {
                var results = await SteamGames.SearchAsync(query, token);
                if (current != generation)
                {
                    return;
                }

                list.ItemsSource = results;
                ShowStatus(results.Count == 0 ? "No Steam games match that." : string.Empty);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                if (current != generation)
                {
                    return;
                }

                ShowStatus("Couldn't reach Steam.");
            }
        };

        search.TextChanged += (_, _) =>
        {
            debounce.Stop();
            debounce.Start();
        };
        list.SelectionChanged += (_, _) =>
        {
            pinned = list.SelectedItem as SteamGame;
            dialog.IsPrimaryButtonEnabled = pinned is not null;
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            chosen = pinned;
            if (chosen is null)
            {
                args.Cancel = true;
            }
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is SteamGame game)
            {
                chosen = game;
                dialog.Hide();
            }
        };
        dialog.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        dialog.Closed += (_, _) =>
        {
            generation++;
            debounce.Stop();
            searchCts?.Cancel();
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary || chosen is not null ? chosen : null;
    }

    private static string? SteamGameName(SteamGame game)
    {
        if (string.IsNullOrWhiteSpace(game.Name) || game.Name == "App " + game.AppId)
        {
            return null;
        }

        return game.Name;
    }

    private static string? JumpIntoActionStartFolder()
    {
        var current = SalsaNOWConfig.Current.JumpIntoActionPath;
        if (!string.IsNullOrWhiteSpace(current))
        {
            var folder = Path.GetDirectoryName(current);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                return folder;
            }
        }

        return Directory.Exists(WindowsDefaultApps.PreferredAppFolder)
            ? WindowsDefaultApps.PreferredAppFolder
            : null;
    }

    private void ShowJumpIntoAction()
    {
        var data = SalsaNOWConfig.Current;
        var steam = IsSteam(data);
        if (steam && !string.IsNullOrWhiteSpace(data.JumpIntoActionSteamId))
        {
            var run = SteamGames.RunUrl(data.JumpIntoActionSteamId);
            if (!string.Equals(data.JumpIntoActionSteamRun, run, StringComparison.Ordinal))
            {
                SalsaNOWConfig.Update(current => current.JumpIntoActionSteamRun = run);
                data = SalsaNOWConfig.Current;
            }
        }

        SelectJumpIntoActionKind(steam ? "steam" : "exe");
        JumpIntoActionPathCard.Visibility = steam ? Visibility.Collapsed : Visibility.Visible;
        JumpIntoActionSteamCard.Visibility = steam ? Visibility.Visible : Visibility.Collapsed;
        ShowJumpIntoActionPath(data.JumpIntoActionPath);
        ShowJumpIntoActionSteam(data.JumpIntoActionSteamId, data.JumpIntoActionSteamName, data.JumpIntoActionSteamRun);
    }

    private void SelectJumpIntoActionKind(string kind)
    {
        var restore = _ready;
        _ready = false;
        for (var i = 0; i < JumpIntoActionKindBox.Items.Count; i++)
        {
            if (JumpIntoActionKindBox.Items[i] is ComboBoxItem item &&
                item.Tag is string tag &&
                string.Equals(tag, kind, StringComparison.OrdinalIgnoreCase))
            {
                JumpIntoActionKindBox.SelectedIndex = i;
                break;
            }
        }

        _ready = restore;
    }

    private void ShowJumpIntoActionPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            JumpIntoActionPathCard.Header = "Program";
            JumpIntoActionPathCard.Description = "Choose an .exe, .lnk, or .url";
            return;
        }

        JumpIntoActionPathCard.Header = Path.GetFileName(path);
        JumpIntoActionPathCard.Description = path;
    }

    private void ShowJumpIntoActionSteam(string? appId, string? name, string? runUrl)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            JumpIntoActionSteamCard.Header = "Steam game";
            JumpIntoActionSteamCard.Description = "Search Steam for a game";
            return;
        }

        JumpIntoActionSteamCard.Header = string.IsNullOrWhiteSpace(name) ? "Steam game" : name;
        JumpIntoActionSteamCard.Description = string.IsNullOrWhiteSpace(runUrl) ? SteamGames.RunUrl(appId) : runUrl;
    }

    private static bool IsSteam(SalsaNOWConfigData data) =>
        string.Equals(data.JumpIntoActionKind, "steam", StringComparison.OrdinalIgnoreCase);

    private void SteamInputSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        SalsaNOWConfig.Update(data => data.SteamInput = SteamInputSwitch.IsOn ? true : null);
    }

    private void EnabledSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        if (EnabledSwitch.IsOn)
        {
            if (!StartupBatchSettings.TryEnable(out var error))
            {
                _ready = false;
                EnabledSwitch.IsOn = false;
                _ready = true;
                ShowError(error);
                return;
            }

            ClearError();
            ShowEditor(StartupBatchSettings.Read());
            return;
        }

        _saveTimer.Stop();
        if (!StartupBatchSettings.TryDisable(ScriptBox.Text, out var disableError))
        {
            _ready = false;
            EnabledSwitch.IsOn = true;
            _ready = true;
            ShowError(disableError);
            return;
        }

        ClearError();
        EditorHost.Visibility = Visibility.Collapsed;
    }

    private void ScriptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || !EnabledSwitch.IsOn)
        {
            return;
        }

        SaveStatus.Text = "Saving…";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveTimer_Tick(object? sender, object e)
    {
        _saveTimer.Stop();
        SaveNow();
    }

    private void SaveNow()
    {
        if (!EnabledSwitch.IsOn)
        {
            return;
        }

        if (StartupBatchSettings.TrySave(ScriptBox.Text, out var error))
        {
            SaveStatus.Text = "Saved";
            ClearError();
            return;
        }

        SaveStatus.Text = "Couldn't save";
        ShowError(error);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ShowEditor(string script)
    {
        var restore = _ready;
        _ready = false;
        ScriptBox.Text = script;
        _ready = restore;
        EditorHost.Visibility = Visibility.Visible;
        SaveStatus.Text = "Saved";
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _ready = false;
        _jumpIntoActionFromUser = false;
        _saveTimer.Stop();
        if (EnabledSwitch.IsOn)
        {
            StartupBatchSettings.TrySave(ScriptBox.Text, out _);
        }
    }
}
