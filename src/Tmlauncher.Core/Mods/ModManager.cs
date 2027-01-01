using System.Text.Json;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Integrity;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;

namespace Tmlauncher.Core.Mods;

/// <summary>
/// Управление модами: обязательный набор из конфига, манифест, включение/отключение,
/// установка с Modrinth, проверка целостности.
/// </summary>
public sealed class ModManager
{
    private readonly ConfigService _config;
    private readonly ModrinthClient _modrinth;
    private readonly LauncherLog _log;
    private readonly object _gate = new();

    public ModManager(ConfigService config, ModrinthClient modrinth, LauncherLog log)
    {
        _config = config;
        _modrinth = modrinth;
        _log = log;
    }

    /// <summary>Slug встроенного мода автовхода AuthMe.</summary>
    public const string AuthModSlug = "tihomirye-authme";
    private const string AuthModFileName = "tihomirye-authme.jar";
    private const string AuthModName = "Tihomirye AuthMe";
    private const string AuthModVersion = "1.0.1";

    public event EventHandler<string>? ProgressChanged;

    private string GameDir => _config.ResolveGameDirectory();
    private string ModsDir => _config.Config.Game.GameDirectory.Length > 0
        ? Path.Combine(GameDir, "mods")
        : Path.Combine(_config.ResolveGameDirectory(), "mods");
    private string ManifestPath => Path.Combine(ModsDir, ".tihomirye-manifest.json");

    public ModManifest LoadManifest()
    {
        try
        {
            if (!File.Exists(ManifestPath))
                return new ModManifest
                {
                    GameVersion = _config.Config.Game.Version,
                    Loader = _config.Config.Game.Loader
                };

            var json = File.ReadAllText(ManifestPath);
            return JsonSerializer.Deserialize<ModManifest>(json, AppJson.Config) ?? new ModManifest();
        }
        catch (Exception ex)
        {
            _log.Warn($"Манифест модов повреждён, будет пересоздан: {ex.Message}");
            return new ModManifest();
        }
    }

    public void SaveManifest(ModManifest manifest)
    {
        Directory.CreateDirectory(ModsDir);
        manifest.GeneratedAt = DateTimeOffset.UtcNow;
        manifest.GameVersion = _config.Config.Game.Version;
        manifest.Loader = _config.Config.Game.Loader;
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, AppJson.Config));
    }

    /// <summary>
    /// Копирует встроенный мод AuthMe из Assets/Mods в папку модов и закрепляет
    /// его в манифесте, чтобы strict-проверка и RemoveUnlisted его не трогали.
    /// </summary>
    public async Task EnsureAuthModAsync(CancellationToken ct = default)
    {
        if (!_config.Config.Server.AuthMe.Enabled)
            return;

        var source = Path.Combine(AppContext.BaseDirectory, "Assets", "Mods", AuthModFileName);
        if (!File.Exists(source))
        {
            _log.Warn($"Встроенный мод AuthMe не найден: {source}");
            return;
        }

        var sourceHash = await Hashing.Sha512FileAsync(source, ct);
        Directory.CreateDirectory(ModsDir);
        var destination = Path.Combine(ModsDir, AuthModFileName);
        var destinationHash = File.Exists(destination)
            ? await Hashing.Sha512FileAsync(destination, ct)
            : "";

        var copied = !string.Equals(sourceHash, destinationHash, StringComparison.OrdinalIgnoreCase);
        if (copied)
        {
            File.Copy(source, destination, overwrite: true);
            _log.Info("Установлен встроенный мод AuthMe.");
        }

        var manifest = LoadManifest();
        var existing = manifest.Mods.FirstOrDefault(m =>
            string.Equals(m.Slug, AuthModSlug, StringComparison.OrdinalIgnoreCase));

        var added = existing is null;
        if (existing is null)
        {
            existing = new ModManifestEntry { Slug = AuthModSlug };
            manifest.Mods.Add(existing);
        }

        existing.Name = AuthModName;
        existing.VersionId = AuthModVersion;
        existing.VersionNumber = AuthModVersion;
        existing.FileName = AuthModFileName;
        existing.Sha512 = sourceHash;
        existing.Size = new FileInfo(source).Length;

        if (copied || added)
            SaveManifest(manifest);
    }

    /// <summary>Список установленных модов (включая отключённые .jar.disabled).</summary>
    public IReadOnlyList<InstalledMod> ListInstalled()
    {
        var manifest = LoadManifest();
        var byFile = manifest.Mods.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);
        var result = new List<InstalledMod>();

        if (!Directory.Exists(ModsDir))
            return result;

        foreach (var path in Directory.EnumerateFiles(ModsDir, "*.jar*"))
        {
            var fileName = Path.GetFileName(path);
            var enabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            var realName = enabled ? fileName : fileName[..^".disabled".Length];
            var info = new FileInfo(path);
            byFile.TryGetValue(realName, out var entry);

            result.Add(new InstalledMod
            {
                FileName = realName,
                DisplayName = entry?.Name ?? Path.GetFileNameWithoutExtension(realName),
                Enabled = enabled,
                Managed = entry is not null,
                Slug = entry?.Slug,
                VersionNumber = entry?.VersionNumber,
                Size = info.Length,
                FilePath = path
            });
        }

        return result
            .OrderByDescending(m => m.Managed)
            .ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Синхронизация обязательных модов: скачать отсутствующие, обновить устаревшие,
    /// удалить управляемые, которых больше нет в конфиге (если разрешено).
    /// </summary>
    public async Task<SyncResult> SyncRequiredModsAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var result = new SyncResult();
        var cfg = _config.Config;
        if (!cfg.Mods.Enabled)
        {
            _log.Info("Синхронизация модов выключена в конфиге.");
            return result;
        }

        Directory.CreateDirectory(ModsDir);
        var manifest = LoadManifest();
        var manifestBySlug = manifest.Mods.ToDictionary(m => m.Slug, StringComparer.OrdinalIgnoreCase);
        var requiredSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AuthModSlug };

        // Шаг 1: выбираем версии (стабильные релизы, явный pin из конфига).
        var candidates = new List<ModCandidate>();

        foreach (var required in cfg.Mods.Required)
        {
            if (string.IsNullOrWhiteSpace(required.Slug))
                continue;

            requiredSlugs.Add(required.Slug);
            var label = string.IsNullOrWhiteSpace(required.Name) ? required.Slug : required.Name;
            progress?.Report($"Проверка {label}…");
            ProgressChanged?.Invoke(this, $"Проверка {label}…");

            try
            {
                var resolved = await ResolveVersionAsync(required, cfg.Game.Version, cfg.Game.Loader, ct);
                if (resolved.Version is null)
                {
                    result.Skipped.Add($"{label}: нет версии под {cfg.Game.Version}/{cfg.Game.Loader}");
                    AddInstalledValidationCandidate(required, manifestBySlug, candidates);
                    continue;
                }

                candidates.Add(new ModCandidate
                {
                    Required = required,
                    Version = resolved.Version,
                    Alternatives = resolved.AllVersions,
                    PinnedInConfig = resolved.Pinned
                });
            }
            catch (Exception ex)
            {
                _log.Error($"Мод {label} не разрешён", ex);
                result.Errors.Add($"{label}: {ex.Message}");
                // Установленная версия остаётся на диске — она всё равно должна участвовать в проверке совместимости.
                AddInstalledValidationCandidate(required, manifestBySlug, candidates);
            }
        }

        // Шаг 2: обязательные зависимости с зафиксированным version_id.
        // Modrinth хранит версию, с которой собран зависимый мод; она помогает
        // сразу взять проверенную пару (Iris 1.11.4 → Sodium 0.9.2). Явный pin
        // из launcher.json важнее подсказки.
        var byProjectId = new Dictionary<string, ModCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate.Version.ProjectId))
                byProjectId[candidate.Version.ProjectId] = candidate;
        }

        foreach (var candidate in candidates.ToList())
        {
            foreach (var dep in candidate.Version.Dependencies.Where(d =>
                         string.Equals(d.DependencyType, "required", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(d.ProjectId) &&
                         !string.IsNullOrWhiteSpace(d.VersionId)))
            {
                if (!byProjectId.TryGetValue(dep.ProjectId!, out var target) ||
                    string.Equals(target.Version.Id, dep.VersionId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (target.PinnedInConfig)
                {
                    _log.Info($"Зависимость {candidate.Required.Slug}: {target.Required.Slug} закреплён в конфиге ({target.Required.Version}), оставляю.");
                    continue;
                }

                var pinned = await _modrinth.GetVersionByIdAsync(dep.VersionId!, ct);
                if (pinned is null)
                    continue;

                target.Version = pinned;
                _log.Info($"Зависимость {candidate.Required.Slug}: {target.Required.Slug} → {pinned.VersionNumber}");
            }
        }

        // Шаг 3: готовим jar (из mods или в кэш) и читаем fabric.mod.json.
        // Modrinth не отдаёт depends/breaks, а именно они ловят несовместимые пары
        // вроде Sodium Extra 0.9.6 (требует Sodium 0.9.4) + Iris 1.11.4 (Sodium 0.9.4 его ломает).
        var context = new SyncContext { MetaCache = LoadMetaCache() };
        foreach (var candidate in candidates)
        {
            try
            {
                await StageCandidateAsync(candidate, manifestBySlug, context, ct);
            }
            catch (Exception ex)
            {
                candidate.Failed = true;
                // Прежняя установленная версия остаётся в игре — проверяем совместимость с ней.
                if (TryReadInstalledMetadata(manifestBySlug, candidate.Required.Slug) is { } fallback)
                {
                    candidate.ExistingPath = fallback.Path;
                    candidate.Metadata = fallback.Metadata;
                }

                _log.Error($"Мод {candidate.Label}: не удалось подготовить {candidate.Version.VersionNumber}", ex);
                result.Errors.Add($"{candidate.Label}: {ex.Message}");
            }
        }

        await ResolveConflictsAsync(candidates, manifestBySlug, context, result, progress, ct);

        // Шаг 4: устанавливаем согласованный набор из кэша.
        foreach (var candidate in candidates)
        {
            var required = candidate.Required;
            var latest = candidate.Version;
            var label = candidate.Label;
            if (candidate.Failed || candidate.ValidationOnly)
                continue;

            try
            {
                if (candidate.ExistingPath is not null)
                {
                    result.Skipped.Add(label);
                    continue;
                }

                if (candidate.CachePath is null)
                {
                    // Метаданные версии уже были в кэше — скачиваем jar только сейчас, когда версия выбрана.
                    candidate.CachePath = await DownloadToCacheAsync(latest, ct);
                }

                var file = PrimaryFile(latest);
                var source = candidate.CachePath;
                var destination = Path.Combine(ModsDir, file.Filename);

                if (manifestBySlug.TryGetValue(required.Slug, out var existing))
                {
                    var existingPath = Path.Combine(ModsDir, existing.FileName);
                    if (File.Exists(existingPath))
                        File.Delete(existingPath);
                }

                var installingNew = !manifestBySlug.ContainsKey(required.Slug);
                File.Copy(source, destination, overwrite: true);

                var entry = new ModManifestEntry
                {
                    Slug = required.Slug,
                    Name = string.IsNullOrWhiteSpace(required.Name) ? label : required.Name,
                    VersionId = latest.Id,
                    VersionNumber = latest.VersionNumber,
                    FileName = file.Filename,
                    Sha512 = await Hashing.Sha512FileAsync(destination, ct),
                    Size = new FileInfo(destination).Length
                };

                if (installingNew)
                    result.Installed.Add(entry.Name);
                else
                    result.Updated.Add(entry.Name);

                manifestBySlug[required.Slug] = entry;
            }
            catch (Exception ex)
            {
                _log.Error($"Мод {label} не установлен", ex);
                result.Errors.Add($"{label}: {ex.Message}");
            }
        }

        if (cfg.Mods.RemoveUnlisted)
        {
            foreach (var stale in manifest.Mods.Where(m => !requiredSlugs.Contains(m.Slug)).ToList())
            {
                var path = Path.Combine(ModsDir, stale.FileName);
                try
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                        result.Removed.Add(stale.Name);
                    }
                    manifestBySlug.Remove(stale.Slug);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Не удалось удалить {stale.FileName}: {ex.Message}");
                }
            }
        }

        if (context.MetaCacheDirty)
            SaveMetaCache(context.MetaCache);

        manifest.Mods = manifestBySlug.Values.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        SaveManifest(manifest);
        CleanupModCache();

        progress?.Report("Моды синхронизированы.");
        _log.Info($"Моды: установлено {result.Installed.Count}, обновлено {result.Updated.Count}, удалено {result.Removed.Count}, пропущено {result.Skipped.Count}, ошибок {result.Errors.Count}.");
        return result;
    }

    /// <summary>
    /// Версия для мода: явный pin из конфига, иначе лучший релиз под игру/загрузчик.
    /// Возвращает также все версии в порядке предпочтения — для отката при конфликте.
    /// </summary>
    private async Task<ResolvedModVersion> ResolveVersionAsync(
        ManagedModConfig required,
        string gameVersion,
        string loader,
        CancellationToken ct)
    {
        var versions = (await _modrinth.GetVersionsAsync(required.Slug, gameVersion, loader, ct))
            .OrderBy(v => VersionTypeRank(v.VersionType))
            .ThenByDescending(v => v.DatePublished)
            .ToList();

        if (IsPinned(required.Version))
        {
            var pinned = versions.FirstOrDefault(v =>
                string.Equals(v.Id, required.Version, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.VersionNumber, required.Version, StringComparison.OrdinalIgnoreCase));
            if (pinned is not null)
                return new ResolvedModVersion(pinned, versions, true);

            _log.Warn($"Версия {required.Version} для {required.Slug} не найдена, беру стабильную.");
        }

        return new ResolvedModVersion(versions.FirstOrDefault(), versions, false);
    }

    private static bool IsPinned(string? version) =>
        !string.IsNullOrWhiteSpace(version) &&
        !string.Equals(version, "latest", StringComparison.OrdinalIgnoreCase);

    private static int VersionTypeRank(string? versionType) => versionType?.ToLowerInvariant() switch
    {
        "release" => 0,
        "beta" => 1,
        "alpha" => 2,
        _ => 3
    };

    private string ModCacheDir => Path.Combine(Path.GetTempPath(), "TihomiryeLauncher", "mod-cache");
    private string ModMetaCachePath => Path.Combine(ModCacheDir, "metadata.json");

    /// <summary>
    /// Подготавливает jar версии: берёт уже установленный и проверенный файл,
    /// иначе скачивает в кэш. Заодно читает fabric.mod.json.
    /// </summary>
    private async Task StageCandidateAsync(
        ModCandidate candidate,
        IReadOnlyDictionary<string, ModManifestEntry> manifestBySlug,
        SyncContext context,
        CancellationToken ct)
    {
        candidate.ExistingPath = null;
        candidate.CachePath = null;
        candidate.Metadata = null;

        manifestBySlug.TryGetValue(candidate.Required.Slug, out var existing);
        var installed = await FindVerifiedInstalledJarAsync(existing, candidate.Version.Id, ct);
        if (installed is not null)
        {
            candidate.ExistingPath = installed;
            candidate.Metadata = FabricModMetadata.TryRead(installed);
            return;
        }

        // Метаданные этой версии уже читали раньше — jar не скачиваем, пока версия не выбрана.
        if (context.MetaCache.TryGetValue(candidate.Version.Id, out var cachedMetadata))
        {
            candidate.Metadata = cachedMetadata.ToMetadata();
            return;
        }

        var cached = await DownloadToCacheAsync(candidate.Version, ct);
        candidate.CachePath = cached;
        candidate.Metadata = FabricModMetadata.TryRead(cached);
        if (candidate.Metadata is not null)
        {
            context.MetaCache[candidate.Version.Id] = ModMetaCacheEntry.From(candidate.Metadata);
            context.MetaCacheDirty = true;
        }
    }

    /// <summary>
    /// Если версию с Modrinth получить не удалось, но мод уже установлен, добавляет
    /// кандидата только для проверки совместимости (ничего не скачивает и не меняет).
    /// </summary>
    private void AddInstalledValidationCandidate(
        ManagedModConfig required,
        IReadOnlyDictionary<string, ModManifestEntry> manifestBySlug,
        List<ModCandidate> candidates)
    {
        if (candidates.Any(c => string.Equals(c.Required.Slug, required.Slug, StringComparison.OrdinalIgnoreCase)))
            return;

        if (TryReadInstalledMetadata(manifestBySlug, required.Slug) is not { } installed)
            return;

        manifestBySlug.TryGetValue(required.Slug, out var entry);
        candidates.Add(new ModCandidate
        {
            Required = required,
            Version = new ModrinthVersion
            {
                Id = entry?.VersionId ?? "",
                VersionNumber = entry?.VersionNumber ?? ""
            },
            PinnedInConfig = true,
            ValidationOnly = true,
            ExistingPath = installed.Path,
            Metadata = installed.Metadata
        });
    }

    private (string Path, FabricModMetadata Metadata)? TryReadInstalledMetadata(
        IReadOnlyDictionary<string, ModManifestEntry> manifestBySlug,
        string slug)
    {
        if (!manifestBySlug.TryGetValue(slug, out var entry) || string.IsNullOrWhiteSpace(entry.FileName))
            return null;

        var path = Path.Combine(ModsDir, entry.FileName);
        if (!File.Exists(path))
            return null;

        var metadata = FabricModMetadata.TryRead(path);
        return metadata is null ? null : (path, metadata);
    }

    private Dictionary<string, ModMetaCacheEntry> LoadMetaCache()
    {
        try
        {
            if (!File.Exists(ModMetaCachePath))
                return new Dictionary<string, ModMetaCacheEntry>(StringComparer.OrdinalIgnoreCase);

            var json = File.ReadAllText(ModMetaCachePath);
            var data = JsonSerializer.Deserialize<Dictionary<string, ModMetaCacheEntry>>(json, AppJson.Config);
            return data is null
                ? new Dictionary<string, ModMetaCacheEntry>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ModMetaCacheEntry>(data, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, ModMetaCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveMetaCache(Dictionary<string, ModMetaCacheEntry> cache)
    {
        try
        {
            Directory.CreateDirectory(ModCacheDir);
            File.WriteAllText(ModMetaCachePath, JsonSerializer.Serialize(cache, AppJson.Config));
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось сохранить кэш метаданных модов: {ex.Message}");
        }
    }

    private async Task<string?> FindVerifiedInstalledJarAsync(ModManifestEntry? existing, string versionId, CancellationToken ct)
    {
        if (existing is null || string.IsNullOrWhiteSpace(existing.FileName))
            return null;
        if (!string.Equals(existing.VersionId, versionId, StringComparison.OrdinalIgnoreCase))
            return null;

        var path = Path.Combine(ModsDir, existing.FileName);
        if (!File.Exists(path))
            return null;

        var hash = await Hashing.Sha512FileAsync(path, ct);
        return string.Equals(hash, existing.Sha512, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private async Task<string> DownloadToCacheAsync(ModrinthVersion version, CancellationToken ct)
    {
        var file = PrimaryFile(version);
        Directory.CreateDirectory(ModCacheDir);
        var cached = Path.Combine(ModCacheDir, file.Filename);
        if (File.Exists(cached) && !string.IsNullOrEmpty(file.Hashes.Sha512))
        {
            var hash = await Hashing.Sha512FileAsync(cached, ct);
            if (string.Equals(hash, file.Hashes.Sha512, StringComparison.OrdinalIgnoreCase))
                return cached;
        }

        return await _modrinth.DownloadAsync(version, ModCacheDir, ct);
    }

    private static ModrinthFile PrimaryFile(ModrinthVersion version) =>
        version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault()
        ?? throw new InvalidOperationException($"У версии {version.VersionNumber} нет файлов.");

    /// <summary>
    /// Проверяет собранный набор по depends/breaks из fabric.mod.json. Если мод
    /// объявляет несовместимость или требует другую версию зависимости, он
    /// откатывается к следующей по старшинству версии, пока набор не станет согласованным.
    /// </summary>
    private async Task ResolveConflictsAsync(
        List<ModCandidate> candidates,
        IReadOnlyDictionary<string, ModManifestEntry> manifestBySlug,
        SyncContext context,
        SyncResult result,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        const int maxSteps = 64;
        for (var step = 0; step < maxSteps; step++)
        {
            var byModId = BuildModMap(candidates);
            ModConflict? conflict = null;
            foreach (var candidate in candidates)
            {
                conflict = FindConflict(candidate, byModId);
                if (conflict is not null)
                    break;
            }

            if (conflict is null)
                return;

            progress?.Report($"Проверка совместимости: {conflict.Source.Label}…");

            // Виновник — мод, который объявляет несовместимость или требует другую версию.
            if (!conflict.Source.PinnedInConfig &&
                !conflict.Source.Failed &&
                await TryDemoteAsync(conflict.Source, manifestBySlug, context, result, ct))
                continue;

            // Если виновник закреплён в конфиге, отступает мод, который он ломает.
            if (conflict.Kind == ConflictKind.Breaks &&
                !conflict.Target.PinnedInConfig &&
                !conflict.Target.Failed &&
                await TryDemoteAsync(conflict.Target, manifestBySlug, context, result, ct))
                continue;

            // Ошибку подготовки jar уже записали в result.Errors — не дублируем её устаревшим конфликтом.
            if (conflict.Source.Failed || conflict.Target.Failed)
                return;

            // Согласовать пару нельзя (мешает явный pin). Не ставим ни одну из сторон,
            // чтобы не заменить рабочий мод на заведомо несовместимый.
            conflict.Source.Failed = true;
            conflict.Target.Failed = true;

            var message = $"Моды несовместимы: {conflict.Source.Label} {conflict.Source.Version.VersionNumber} {conflict.Reason}.";
            _log.Warn(message);
            result.Errors.Add(message);
            return;
        }

        const string limitMessage = "Не удалось подобрать совместимый набор модов за отведённое число шагов.";
        _log.Warn(limitMessage);
        result.Errors.Add(limitMessage);
    }

    private static Dictionary<string, ModCandidate> BuildModMap(IEnumerable<ModCandidate> candidates)
    {
        var map = new Dictionary<string, ModCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            var metadata = candidate.Metadata;
            if (metadata is not null && !string.IsNullOrWhiteSpace(metadata.Id))
                map[metadata.Id] = candidate;
        }

        foreach (var candidate in candidates)
        {
            var metadata = candidate.Metadata;
            if (metadata is null)
                continue;

            foreach (var alias in metadata.Provides)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                    map.TryAdd(alias, candidate);
            }
        }

        return map;
    }

    private static ModConflict? FindConflict(ModCandidate source, IReadOnlyDictionary<string, ModCandidate> byModId)
    {
        var metadata = source.Metadata;
        if (metadata is null)
            return null;

        foreach (var (dependencyId, predicates) in metadata.Depends)
        {
            if (!byModId.TryGetValue(dependencyId, out var target) || ReferenceEquals(source, target))
                continue;

            var targetVersion = target.Metadata is null ? null : FabricVersion.TryParse(target.Metadata.Version);
            if (targetVersion is null)
                continue;

            if (MatchesAnyPredicate(predicates, targetVersion) == false)
            {
                return new ModConflict(source, target, ConflictKind.Depends,
                    $"требует {dependencyId} {string.Join(" | ", predicates)}, выбран {target.Metadata!.Version}");
            }
        }

        foreach (var (targetId, predicates) in metadata.Breaks)
        {
            if (!byModId.TryGetValue(targetId, out var target) || ReferenceEquals(source, target))
                continue;

            var targetVersion = target.Metadata is null ? null : FabricVersion.TryParse(target.Metadata.Version);
            if (targetVersion is null)
                continue;

            if (MatchesAnyPredicate(predicates, targetVersion) == true)
            {
                return new ModConflict(source, target, ConflictKind.Breaks,
                    $"несовместим с {targetId} {target.Metadata!.Version} (breaks {string.Join(" | ", predicates)})");
            }
        }

        return null;
    }

    /// <summary>Массив предикатов — это ИЛИ; null означает «не удалось разобрать».</summary>
    private static bool? MatchesAnyPredicate(IReadOnlyList<string> predicates, FabricVersion version)
    {
        if (predicates.Count == 0)
            return true;

        var anyParsed = false;
        foreach (var predicate in predicates)
        {
            var range = FabricVersionRange.TryParse(predicate);
            if (range is null)
                continue;

            anyParsed = true;
            if (range.Matches(version))
                return true;
        }

        return anyParsed ? false : null;
    }

    private async Task<bool> TryDemoteAsync(
        ModCandidate candidate,
        IReadOnlyDictionary<string, ModManifestEntry> manifestBySlug,
        SyncContext context,
        SyncResult result,
        CancellationToken ct)
    {
        var current = candidate.Version;
        var next = candidate.Alternatives
            .Where(v => !string.Equals(v.Id, current.Id, StringComparison.OrdinalIgnoreCase))
            .Where(v => !candidate.TriedVersions.Contains(v.Id))
            .Where(v => v.DatePublished < current.DatePublished)
            .FirstOrDefault();

        if (next is null)
        {
            _log.Warn($"Мод {candidate.Label}: версии старше {current.VersionNumber} для отката не нашлось.");
            return false;
        }

        candidate.TriedVersions.Add(current.Id);
        candidate.Version = next;
        _log.Info($"Мод {candidate.Label}: {current.VersionNumber} не подходит, пробую {next.VersionNumber}.");

        try
        {
            await StageCandidateAsync(candidate, manifestBySlug, context, ct);
            return true;
        }
        catch (Exception ex)
        {
            candidate.Failed = true;
            _log.Error($"Мод {candidate.Label}: не удалось подготовить {next.VersionNumber}", ex);
            result.Errors.Add($"{candidate.Label}: {ex.Message}");
            return false;
        }
    }

    private void CleanupModCache()
    {
        try
        {
            if (!Directory.Exists(ModCacheDir))
                return;

            foreach (var file in Directory.EnumerateFiles(ModCacheDir))
            {
                if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(ModMetaCachePath), StringComparison.OrdinalIgnoreCase))
                    continue;

                File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось очистить кэш модов: {ex.Message}");
        }
    }

    private sealed class SyncContext
    {
        public Dictionary<string, ModMetaCacheEntry> MetaCache { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public bool MetaCacheDirty { get; set; }
    }

    private sealed class ModMetaCacheEntry
    {
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        public List<string> Provides { get; set; } = new();
        public Dictionary<string, List<string>> Depends { get; set; } = new();
        public Dictionary<string, List<string>> Breaks { get; set; } = new();

        public static ModMetaCacheEntry From(FabricModMetadata metadata) => new()
        {
            Id = metadata.Id,
            Version = metadata.Version,
            Provides = metadata.Provides.ToList(),
            Depends = metadata.Depends.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
            Breaks = metadata.Breaks.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())
        };

        public FabricModMetadata ToMetadata()
        {
            var depends = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in Depends)
                depends[key] = value;

            var breaks = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in Breaks)
                breaks[key] = value;

            return FabricModMetadata.Create(Id, Version, Provides, depends, breaks);
        }
    }

    /// <summary>Установить мод с Modrinth по slug.</summary>
    public async Task<InstalledMod?> InstallFromModrinthAsync(string slug, CancellationToken ct = default)
    {
        var cfg = _config.Config;
        var latest = await _modrinth.GetLatestVersionAsync(slug, cfg.Game.Version, cfg.Game.Loader, ct: ct);
        if (latest is null)
            return null;

        Directory.CreateDirectory(ModsDir);
        var downloaded = await _modrinth.DownloadAsync(latest, ModsDir, ct);

        var manifest = LoadManifest();
        var project = await _modrinth.GetProjectAsync(slug, ct);
        var entry = new ModManifestEntry
        {
            Slug = slug,
            Name = project?.Title ?? slug,
            VersionId = latest.Id,
            VersionNumber = latest.VersionNumber,
            FileName = Path.GetFileName(downloaded),
            Sha512 = await Hashing.Sha512FileAsync(downloaded, ct),
            Size = new FileInfo(downloaded).Length
        };

        manifest.Mods.RemoveAll(m => string.Equals(m.Slug, slug, StringComparison.OrdinalIgnoreCase));
        manifest.Mods.Add(entry);
        SaveManifest(manifest);

        return ListInstalled().FirstOrDefault(m => string.Equals(m.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Включить/отключить мод переименованием .jar ↔ .jar.disabled.</summary>
    public bool SetEnabled(InstalledMod mod, bool enabled)
    {
        try
        {
            var current = mod.FilePath;
            if (!File.Exists(current))
                return false;

            if (enabled && current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                var target = current[..^".disabled".Length];
                if (File.Exists(target)) File.Delete(target);
                File.Move(current, target);
            }
            else if (!enabled && current.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                var target = current + ".disabled";
                if (File.Exists(target)) File.Delete(target);
                File.Move(current, target);
            }

            _log.Info($"Мод {mod.FileName}: {(enabled ? "включён" : "отключён")}.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Не удалось переключить {mod.FileName}", ex);
            return false;
        }
    }

    /// <summary>Удалить мод с диска (и из манифеста, если управляемый).</summary>
    public bool Delete(InstalledMod mod)
    {
        try
        {
            if (File.Exists(mod.FilePath))
                File.Delete(mod.FilePath);

            if (mod.Managed && mod.Slug is not null)
            {
                var manifest = LoadManifest();
                manifest.Mods.RemoveAll(m => string.Equals(m.Slug, mod.Slug, StringComparison.OrdinalIgnoreCase));
                SaveManifest(manifest);
            }

            _log.Info($"Мод удалён: {mod.FileName}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Не удалось удалить {mod.FileName}", ex);
            return false;
        }
    }

    /// <summary>Строка-отпечаток сборки для отчёта античита.</summary>
    public async Task<string> ComputeModsHashAsync(CancellationToken ct = default)
    {
        var files = ListInstalled()
            .Where(m => m.Enabled)
            .OrderBy(m => m.FileName, StringComparer.Ordinal)
            .ToList();

        using var sha = System.Security.Cryptography.SHA256.Create();
        foreach (var mod in files)
        {
            var hash = await Hashing.Sha512FileAsync(mod.FilePath, ct);
            var bytes = System.Text.Encoding.UTF8.GetBytes($"{mod.FileName}:{hash}\n");
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private sealed record ResolvedModVersion(ModrinthVersion? Version, List<ModrinthVersion> AllVersions, bool Pinned);

    private sealed class ModCandidate
    {
        public ManagedModConfig Required { get; init; } = new();
        public ModrinthVersion Version { get; set; } = new();
        public List<ModrinthVersion> Alternatives { get; init; } = new();
        public bool PinnedInConfig { get; init; }
        public HashSet<string> TriedVersions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? ExistingPath { get; set; }
        public string? CachePath { get; set; }
        public FabricModMetadata? Metadata { get; set; }
        public bool Failed { get; set; }
        /// <summary>Кандидат из уже установленного jar: участвует только в проверке конфликтов.</summary>
        public bool ValidationOnly { get; init; }

        public string Label => string.IsNullOrWhiteSpace(Required.Name) ? Required.Slug : Required.Name;
    }

    private enum ConflictKind
    {
        Depends,
        Breaks
    }

    private sealed record ModConflict(ModCandidate Source, ModCandidate Target, ConflictKind Kind, string Reason);
}
