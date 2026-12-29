using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace Monana;

// MelonLoader / BepInEx support lives in this separate partial file so external
// XAML designers regenerating MainWindow.axaml.cs never wipe it out.
public partial class MainWindow
{
    private enum LoaderKind
    {
        None,
        BepInEx,
        MelonLoader
    }

    private sealed class LoaderSettings
    {
        public string GamePath { get; set; } = "";
        public string LoaderMode { get; set; } = "Auto";
    }

    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(5) };
    private Action? _pendingWarningConfirm;
    private bool _loaderUiReady;

    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Monana", "settings.json");

    private static LoaderSettings LoadLoaderSettings()
    {
        try
        {
            if (File.Exists(SettingsFile))
                return JsonSerializer.Deserialize<LoaderSettings>(File.ReadAllText(SettingsFile)) ?? new LoaderSettings();
        }
        catch
        {
            // Ignore corrupt/unreadable settings and fall back to defaults.
        }
        return new LoaderSettings();
    }

    private void SaveLoaderSettings()
    {
        if (!_loaderUiReady) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            var settings = new LoaderSettings
            {
                GamePath = GamePathBox.Text?.Trim() ?? "",
                LoaderMode = (LoaderModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Auto"
            };
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings));
        }
        catch
        {
            // Best-effort persistence.
        }
    }

    private void InitializeLoaderUi()
    {
        var settings = LoadLoaderSettings();
        if (!string.IsNullOrWhiteSpace(settings.GamePath))
            GamePathBox.Text = settings.GamePath;

        foreach (var item in LoaderModeBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag as string == settings.LoaderMode)
            {
                LoaderModeBox.SelectedItem = item;
                break;
            }
        }

        _loaderUiReady = true;
        RefreshLoaderUi();
    }

    private string GameDir => GamePathBox.Text?.Trim() ?? "";

    private bool HasBepInEx => !string.IsNullOrEmpty(GameDir) &&
                               Directory.Exists(Path.Combine(GameDir, "BepInEx"));

    private bool HasMelonLoader => !string.IsNullOrEmpty(GameDir) &&
                                   Directory.Exists(Path.Combine(GameDir, "MelonLoader"));

    private LoaderKind GetActiveLoader()
    {
        var mode = (LoaderModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Auto";
        if (mode == "BepInEx") return LoaderKind.BepInEx;
        if (mode == "MelonLoader") return LoaderKind.MelonLoader;

        if (HasMelonLoader && !HasBepInEx) return LoaderKind.MelonLoader;
        if (HasBepInEx) return LoaderKind.BepInEx;
        if (HasMelonLoader) return LoaderKind.MelonLoader;
        return LoaderKind.None;
    }

    private static string LoaderName(LoaderKind loader) => loader switch
    {
        LoaderKind.BepInEx => "BepInEx",
        LoaderKind.MelonLoader => "MelonLoader",
        _ => "no loader"
    };

    private string ModDirectory(LoaderKind loader)
    {
        return loader == LoaderKind.MelonLoader
            ? Path.Combine(GameDir, "MelonLoader", "Mods")
            : Path.Combine(GameDir, "BepInEx", "plugins");
    }

    private void RefreshLoaderUi()
    {
        if (BepInExBadge is null || MelonLoaderBadge is null || ActiveLoaderText is null) return;

        BepInExBadge.Background = Brush.Parse(HasBepInEx ? "#0D6532" : "#34363C");
        BepInExBadgeText.Foreground = Brush.Parse(HasBepInEx ? "#1BD96A" : "#7A7A7A");

        MelonLoaderBadge.Background = Brush.Parse(HasMelonLoader ? "#3A3018" : "#34363C");
        MelonLoaderBadgeText.Foreground = Brush.Parse(HasMelonLoader ? "#F5C542" : "#7A7A7A");

        var active = GetActiveLoader();
        ActiveLoaderText.Text = active switch
        {
            LoaderKind.MelonLoader => "Active loader: MelonLoader\nMods install to MelonLoader/Mods",
            LoaderKind.BepInEx => "Active loader: BepInEx\nMods install to BepInEx/plugins",
            _ => "No loader detected yet.\nChoose one above to pick a target."
        };
    }

    private static bool IsMelonTag(string text) =>
        text.Equals("MelonLoader", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("Melon Loader", StringComparison.OrdinalIgnoreCase);

    private static LoaderKind GetCardLoader(Border? card)
    {
        if (card is null) return LoaderKind.None;

        var tags = card.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text?.Trim() ?? "")
            .ToList();

        var bep = tags.Any(t => t.Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
        var melon = tags.Any(IsMelonTag);

        if (bep && !melon) return LoaderKind.BepInEx;
        if (melon && !bep) return LoaderKind.MelonLoader;
        return LoaderKind.None;
    }

    private void ShowLoaderWarning(string title, string message, string detail, Action onConfirm)
    {
        WarningTitle.Text = title;
        WarningMessage.Text = message;
        WarningDetail.Text = detail;
        _pendingWarningConfirm = onConfirm;
        WarningOverlay.IsVisible = true;
    }

    private async Task DownloadModAsync(Button button, string url, string targetDir)
    {
        button.IsEnabled = false;
        StatusText.Text = "Downloading...";
        try
        {
            var bytes = await DownloadHttp.GetByteArrayAsync(url);
            Directory.CreateDirectory(targetDir);

            var fileName = Path.GetFileName(new Uri(url).LocalPath);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "Mod.dll";
            var file = Path.Combine(targetDir, fileName);
            await File.WriteAllBytesAsync(file, bytes);
            StatusText.Text = "Installed to " + file;
            button.Content = "Reinstall";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Install failed: " + ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task HandleModInstallAsync(Button button)
    {
        if (button.Tag is not string url || string.IsNullOrWhiteSpace(url)) return;

        var game = GameDir;
        if (string.IsNullOrEmpty(game) || !Directory.Exists(game))
        {
            StatusText.Text = "Choose your Gorilla Tag folder first.";
            return;
        }

        var card = button.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Tag is string);
        var modName = card?.GetVisualDescendants().OfType<TextBlock>()
                          .FirstOrDefault(t => t.FontSize >= 17)?.Text ?? "This mod";
        var cardLoader = GetCardLoader(card);
        var activeLoader = GetActiveLoader();

        if (cardLoader != LoaderKind.None && activeLoader != LoaderKind.None &&
            cardLoader != activeLoader)
        {
            var modLoaderName = LoaderName(cardLoader);
            var activeLoaderName = LoaderName(activeLoader);
            var targetDir = ModDirectory(cardLoader);

            ShowLoaderWarning(
                $"{modLoaderName} mod, but you use {activeLoaderName}",
                $"{modName} is tagged for {modLoaderName}, but your active loader is {activeLoaderName}. " +
                $"A {modLoaderName} mod will not load under {activeLoaderName} and can break or crash the game if loaded by the wrong loader.",
                $"Target folder: {targetDir}\nTo load it in {activeLoaderName}, look for a {activeLoaderName} version of {modName} instead.",
                () => _ = DownloadModAsync(button, url, targetDir));

            StatusText.Text = $"Warning: {modName} ({modLoaderName}) does not match your active loader ({activeLoaderName}).";
            return;
        }

        var targetLoader = cardLoader != LoaderKind.None ? cardLoader : activeLoader;
        if (targetLoader == LoaderKind.None) targetLoader = LoaderKind.BepInEx;

        if (targetLoader == LoaderKind.BepInEx)
        {
            if (!Directory.Exists(Path.Combine(game, "BepInEx")))
            {
                StatusText.Text = "BepInEx isn't in that folder. Install BepInEx first.";
                return;
            }
        }
        else
        {
            if (!Directory.Exists(Path.Combine(game, "MelonLoader")))
            {
                StatusText.Text = "MelonLoader isn't in that folder. Install MelonLoader first.";
                return;
            }
        }

        await DownloadModAsync(button, url, ModDirectory(targetLoader));
    }

    private async Task BrowseForGameFolderAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = "Select your Gorilla Tag folder" });

            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
                GamePathBox.Text = path;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Couldn't open folder picker: " + ex.Message;
        }
    }

    private void HandleWindowOpened()
    {
        if (!_loaderUiReady) InitializeLoaderUi();
        else RefreshLoaderUi();
        StartVersionCheck();
    }

    private void HandleGamePathBoxChanged()
    {
        if (!_loaderUiReady) return;
        RefreshLoaderUi();
        SaveLoaderSettings();
    }

    private void HandleLoaderModeBoxChanged()
    {
        if (!_loaderUiReady) return;
        RefreshLoaderUi();
        SaveLoaderSettings();
    }

    private void CancelLoaderWarning()
    {
        _pendingWarningConfirm = null;
        WarningOverlay.IsVisible = false;
        StatusText.Text = "Install cancelled.";
    }

    private void ConfirmLoaderWarning()
    {
        var action = _pendingWarningConfirm;
        _pendingWarningConfirm = null;
        WarningOverlay.IsVisible = false;
        action?.Invoke();
    }
}
