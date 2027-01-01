using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tmlauncher.App.Services;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;
using Tmlauncher.Core.Mods;

namespace Tmlauncher.App.ViewModels;

/// <summary>Страница модов: установленные, синхронизация, поиск и установка с Modrinth.</summary>
public partial class ModsViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly ModManager _mods;
    private readonly ModrinthClient _modrinth;
    private readonly LauncherLog _log;
    private readonly UiService _ui;

    public ModsViewModel(
        ConfigService config,
        ModManager mods,
        ModrinthClient modrinth,
        LauncherLog log,
        UiService ui)
    {
        _config = config;
        _mods = mods;
        _modrinth = modrinth;
        _log = log;
        _ui = ui;

        LoadInstalled();
    }

    public ObservableCollection<ModItemViewModel> Installed { get; } = new();
    public ObservableCollection<ModSearchItem> SearchResults { get; } = new();

    [ObservableProperty] private string _installedCountText = "";
    [ObservableProperty] private string _managedCountText = "";
    [ObservableProperty] private bool _hasInstalled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;
    public bool IsNotBusy => !IsBusy;
    [ObservableProperty] private string _statusText = "";

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _searchStatus = "";
    [ObservableProperty] private bool _hasSearchResults;
    [ObservableProperty] private bool _hasSearched;

    public bool IsModsEnabled => _config.Config.Mods.Enabled;

    public void LoadInstalled()
    {
        Installed.Clear();
        foreach (var mod in _mods.ListInstalled())
            Installed.Add(new ModItemViewModel(mod));

        HasInstalled = Installed.Count > 0;
        InstalledCountText = $"Установлено: {Installed.Count}";
        ManagedCountText = $"Управляемых: {Installed.Count(m => m.IsManaged)}";
        OnPropertyChanged(nameof(IsModsEnabled));
    }

    [RelayCommand]
    private void Refresh()
    {
        LoadInstalled();
        StatusText = "Список обновлён.";
    }

    [RelayCommand]
    private async Task SyncAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "Синхронизирую обязательные моды…";
        try
        {
            var progress = new Progress<string>(text => StatusText = text);
            var result = await _mods.SyncRequiredModsAsync(progress);

            var parts = new List<string>();
            if (result.Installed.Count > 0) parts.Add($"установлено {result.Installed.Count}");
            if (result.Updated.Count > 0) parts.Add($"обновлено {result.Updated.Count}");
            if (result.Removed.Count > 0) parts.Add($"удалено {result.Removed.Count}");
            if (result.Skipped.Count > 0) parts.Add($"без изменений {result.Skipped.Count}");
            if (result.Errors.Count > 0) parts.Add($"ошибок {result.Errors.Count}");

            StatusText = parts.Count > 0
                ? "Готово: " + string.Join(", ", parts) + "."
                : "Готово.";

            if (result.Errors.Count > 0)
            {
                StatusText = "Ошибки: " + string.Join("; ", result.Errors);
                _ui.Error("Моды", StatusText);
            }

            LoadInstalled();
        }
        catch (Exception ex)
        {
            _log.Error("Синхронизация модов не удалась", ex);
            StatusText = "Ошибка: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Toggle(ModItemViewModel? item)
    {
        if (item is null)
            return;

        if (_mods.SetEnabled(item.Model, !item.Model.Enabled))
        {
            StatusText = $"{item.DisplayName}: {(item.Model.Enabled ? "отключён" : "включён")}.";
            LoadInstalled();
        }
        else
        {
            StatusText = $"Не удалось переключить {item.DisplayName}.";
        }
    }

    [RelayCommand]
    private void Delete(ModItemViewModel? item)
    {
        if (item is null)
            return;

        if (!_ui.Confirm("Удалить мод?", $"Удалить «{item.DisplayName}»?\n\n{item.FileName}"))
            return;

        if (_mods.Delete(item.Model))
        {
            StatusText = $"Удалён: {item.DisplayName}.";
            LoadInstalled();
        }
        else
        {
            StatusText = $"Не удалось удалить {item.DisplayName}.";
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (IsSearching)
            return;

        var query = SearchQuery.Trim();
        if (query.Length == 0)
        {
            SearchStatus = "Введите название мода.";
            return;
        }

        IsSearching = true;
        HasSearched = true;
        SearchStatus = "Ищу на Modrinth…";
        SearchResults.Clear();
        HasSearchResults = false;
        try
        {
            var cfg = _config.Config;
            var found = await _modrinth.SearchAsync(query, cfg.Game.Version, cfg.Game.Loader, 12);
            foreach (var project in found)
                SearchResults.Add(new ModSearchItem(project));

            HasSearchResults = SearchResults.Count > 0;
            SearchStatus = HasSearchResults
                ? $"Найдено: {SearchResults.Count}"
                : "Ничего не найдено. Проверьте название или версию игры.";
        }
        catch (Exception ex)
        {
            _log.Error("Поиск модов не удался", ex);
            SearchStatus = "Ошибка поиска: " + ex.Message;
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task InstallAsync(ModSearchItem? item)
    {
        if (item is null || IsBusy)
            return;

        IsBusy = true;
        StatusText = $"Устанавливаю «{item.Title}»…";
        try
        {
            var installed = await _mods.InstallFromModrinthAsync(item.Project.Slug);
            if (installed is null)
            {
                StatusText = $"Для «{item.Title}» нет версии под {_config.Config.Game.Version}/{_config.Config.Game.Loader}.";
                return;
            }

            StatusText = $"Установлен: {installed.DisplayName}.";
            LoadInstalled();
        }
        catch (Exception ex)
        {
            _log.Error($"Установка мода {item.Title} не удалась", ex);
            StatusText = "Ошибка: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenModsFolder() => _ui.OpenPath(Path.Combine(_config.ResolveGameDirectory(), "mods"));
}

public sealed class ModItemViewModel
{
    public ModItemViewModel(InstalledMod model) => Model = model;

    public InstalledMod Model { get; }

    public string DisplayName => Model.DisplayName;
    public string FileName => Model.FileName;
    public bool IsManaged => Model.Managed;
    public bool IsEnabled => Model.Enabled;
    public string VersionText => string.IsNullOrWhiteSpace(Model.VersionNumber) ? "" : $"v{Model.VersionNumber}";
    public string TypeText => Model.Managed ? "управляемый лаунчером" : "свой мод";
    public string ToggleText => Model.Enabled ? "Отключить" : "Включить";
    public string SizeText => FormatSize(Model.Size);

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }
}

public sealed class ModSearchItem
{
    public ModSearchItem(ModrinthProject project) => Project = project;

    public ModrinthProject Project { get; }
    public string Title => Project.Title;
    public string Description => Project.Description;
    public string Author => string.IsNullOrWhiteSpace(Project.Author) ? "" : $"от {Project.Author}";
    public bool HasIcon => !string.IsNullOrWhiteSpace(Project.IconUrl);
}
