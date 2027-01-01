using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Mods;

namespace Tmlauncher.Core.Integrity;

public sealed class IntegrityReport
{
    public bool Ok { get; set; } = true;
    public List<string> Missing { get; } = new();
    public List<string> Modified { get; } = new();
    public List<string> Unknown { get; } = new();
    public string ModsHash { get; set; } = "";
    public int CheckedFiles { get; set; }

    public string Summary => Ok
        ? $"Проверено файлов: {CheckedFiles}, изменений нет."
        : $"Проблемы: отсутствуют {Missing.Count}, изменены {Modified.Count}, лишние {Unknown.Count}.";
}

/// <summary>
/// Проверка целостности клиента: обязательные моды по подписанному манифесту,
/// strict-режим против неизвестных jar, отпечаток сборки для античита.
/// </summary>
public sealed class IntegrityService
{
    private readonly ConfigService _config;
    private readonly ModManager _mods;
    private readonly LauncherLog _log;

    public IntegrityService(ConfigService config, ModManager mods, LauncherLog log)
    {
        _config = config;
        _mods = mods;
        _log = log;
    }

    public async Task<IntegrityReport> VerifyAsync(CancellationToken ct = default)
    {
        var report = new IntegrityReport();
        var manifest = _mods.LoadManifest();
        var installed = _mods.ListInstalled();
        var installedByFile = installed.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);
        var managedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in manifest.Mods)
        {
            managedFiles.Add(entry.FileName);

            if (!installedByFile.TryGetValue(entry.FileName, out var mod) || !mod.Enabled)
            {
                report.Missing.Add(entry.Name);
                continue;
            }

            var actual = await Hashing.Sha512FileAsync(mod.FilePath, ct);
            report.CheckedFiles++;

            if (!string.Equals(actual, entry.Sha512, StringComparison.OrdinalIgnoreCase))
                report.Modified.Add(entry.Name);
        }

        if (_config.Config.Mods.StrictIntegrity)
        {
            foreach (var mod in installed.Where(m => m.Enabled && !managedFiles.Contains(m.FileName)))
                report.Unknown.Add(mod.FileName);
        }

        report.Ok = report.Missing.Count == 0 && report.Modified.Count == 0 && report.Unknown.Count == 0;
        report.ModsHash = await _mods.ComputeModsHashAsync(ct);

        if (report.Ok)
            _log.Info($"Целостность в порядке. {report.Summary} modsHash={report.ModsHash[..12]}…");
        else
            _log.Warn($"Целостность нарушена. {report.Summary}");

        return report;
    }
}
