using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Vazante.Core;

public sealed record RegValueBackup(string Name, RegistryValueKind Kind, string? StringData, string? BinaryBase64, string[]? MultiData, long? NumberData);

public sealed record RegKeyBackup(string FullPath, IReadOnlyList<RegValueBackup> Values);

public sealed record RegBackupRecord(string Id, string ProgramName, string? BatchId, DateTime CreatedUtc, IReadOnlyList<RegKeyBackup> Keys, string RegFilePath);

public sealed record RegRestoreResult(int Restored, int Skipped, IReadOnlyList<(string Path, string Reason)> Failed);

/// <summary>
/// Backup automatico de chaves/valores de Registro antes da limpeza profunda, gerando tanto um arquivo .reg
/// padrao do Windows (versao 5.00) quanto manifesto JSON estrito para restauracao 100% reversivel sob allowlist.
/// </summary>
public static class RegBackup
{
    static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DirOf(Env env) => Path.Combine(env.DataDir, "reg-backups");

    static bool IsSafeId(string id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 80
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Captura os dados atuais de chaves/valores de registro antes de remove-los e grava .reg + .json.</summary>
    public static RegBackupRecord? Capture(Env env, InstalledProgram program, string? batchId, IReadOnlyList<LeftoverItem> regItems)
    {
        var keys = new List<RegKeyBackup>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in regItems)
        {
            if (item.Kind == LeftoverKind.RegistryKey && DeepUninstall.IsSafeRegistryKey(item.Path, program.RegistryKey))
                CaptureTree(item.Path, keys, seen, depth: 0);
            else if (item.Kind == LeftoverKind.RegistryValue && !string.IsNullOrEmpty(item.ValueName)
                && item.Path.Equals(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase))
                CaptureSingleValue(item.Path, item.ValueName, keys);
        }

        if (keys.Count == 0) return null;
        return SaveSnapshot(env, program.Name, batchId, keys);
    }

    /// <summary>Salva um snapshot ja montado em disco (.reg + .json). Util tambem para testes deterministicos.</summary>
    public static RegBackupRecord SaveSnapshot(Env env, string programName, string? batchId, IReadOnlyList<RegKeyBackup> keys)
    {
        var dir = DirOf(env);
        Directory.CreateDirectory(dir);
        var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var regPath = Path.Combine(dir, id + ".reg");
        var jsonPath = Path.Combine(dir, id + ".json");
        var record = new RegBackupRecord(id, programName, batchId, DateTime.UtcNow, keys, regPath);
        File.WriteAllText(regPath, FormatRegFile(keys), Encoding.Unicode);
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(record, JsonOpts), Encoding.UTF8);
        return record;
    }

    public static IReadOnlyList<RegBackupRecord> List(Env env)
    {
        var dir = DirOf(env);
        if (!Directory.Exists(dir)) return [];
        var result = new List<RegBackupRecord>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var rec = JsonSerializer.Deserialize<RegBackupRecord>(File.ReadAllText(file, Encoding.UTF8), JsonOpts);
                if (rec is not null && IsSafeId(rec.Id) && rec.Keys.Count > 0) result.Add(rec);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return result.OrderByDescending(r => r.CreatedUtc).ToList();
    }

    public static RegBackupRecord? FindForBatch(Env env, string batchId) =>
        string.IsNullOrWhiteSpace(batchId) ? null : List(env).FirstOrDefault(r => string.Equals(r.BatchId, batchId, StringComparison.OrdinalIgnoreCase));

    public static void Delete(Env env, string id)
    {
        if (!IsSafeId(id)) throw new InvalidOperationException("identificador de backup invalido");
        var dir = DirOf(env);
        foreach (var ext in new[] { ".json", ".reg" })
        {
            var path = Path.Combine(dir, id + ext);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public static Task<RegRestoreResult> RestoreAsync(Env env, string id, CancellationToken ct = default) => Task.Run(() =>
    {
        env.RefuseElevated();
        if (!IsSafeId(id)) throw new InvalidOperationException("identificador de backup invalido");
        var jsonPath = Path.Combine(DirOf(env), id + ".json");
        if (!File.Exists(jsonPath)) return new RegRestoreResult(0, 1, [(id, "nao encontrado")]);
        var rec = JsonSerializer.Deserialize<RegBackupRecord>(File.ReadAllText(jsonPath, Encoding.UTF8), JsonOpts);
        if (rec is null) return new RegRestoreResult(0, 1, [(id, "arquivo corrompido")]);

        var restored = 0;
        var skipped = 0;
        var failed = new List<(string Path, string Reason)>();

        using (OpLock.Acquire(env.LockName))
        {
            foreach (var key in rec.Keys)
            {
                ct.ThrowIfCancellationRequested();
                var isRun = key.FullPath.Equals(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase);
                var isUninstall = key.FullPath.Contains(@"\Microsoft\Windows\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase);
                if (!isRun && !DeepUninstall.IsSafeRegistryKey(key.FullPath, isUninstall ? key.FullPath : null))
                {
                    skipped++;
                    failed.Add((key.FullPath, "pasta protegida"));
                    continue;
                }
                if (DeepUninstall.ParseRegistryPath(key.FullPath) is not { } parsed)
                {
                    skipped++;
                    failed.Add((key.FullPath, "pasta protegida"));
                    continue;
                }
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, parsed.View);
                    using var sub = baseKey.CreateSubKey(parsed.SubPath, writable: true);
                    if (sub is null) { skipped++; failed.Add((key.FullPath, "acesso negado")); continue; }
                    foreach (var v in key.Values)
                    {
                        var val = Materialize(v);
                        if (val is not null) sub.SetValue(v.Name, val, v.Kind);
                    }
                    restored++;
                }
                catch (Exception e) when (e is UnauthorizedAccessException or SecurityException)
                {
                    skipped++;
                    failed.Add((key.FullPath, "acesso negado"));
                }
                catch (IOException e)
                {
                    skipped++;
                    failed.Add((key.FullPath, Native.Reason(e)));
                }
            }
        }

        if (skipped == 0) Delete(env, id);
        env.Activity.Add(new(DateTime.UtcNow, "programas", "restaurar registro: " + rec.ProgramName, restored, skipped, 0, null));
        return new RegRestoreResult(restored, skipped, failed);
    }, ct);

    static void CaptureTree(string fullPath, List<RegKeyBackup> output, HashSet<string> seen, int depth)
    {
        if (depth > 8 || output.Count >= 256 || !seen.Add(fullPath)) return;
        if (DeepUninstall.ParseRegistryPath(fullPath) is not { } parsed) return;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, parsed.View);
            using var key = baseKey.OpenSubKey(parsed.SubPath);
            if (key is null) return;
            var values = new List<RegValueBackup>();
            foreach (var name in key.GetValueNames())
            {
                if (ReadValue(key, name) is { } vb) values.Add(vb);
            }
            output.Add(new(fullPath, values));
            foreach (var child in key.GetSubKeyNames())
                CaptureTree(fullPath + "\\" + child, output, seen, depth + 1);
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
    }

    static void CaptureSingleValue(string fullPath, string valueName, List<RegKeyBackup> output)
    {
        if (DeepUninstall.ParseRegistryPath(fullPath) is not { } parsed) return;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, parsed.View);
            using var key = baseKey.OpenSubKey(parsed.SubPath);
            if (key is null || ReadValue(key, valueName) is not { } vb) return;
            output.Add(new(fullPath, [vb]));
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
    }

    static RegValueBackup? ReadValue(RegistryKey key, string name)
    {
        var kind = key.GetValueKind(name);
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString when raw is string s => new(name, kind, s, null, null, null),
            RegistryValueKind.DWord when raw is int i => new(name, kind, null, null, null, i),
            RegistryValueKind.QWord when raw is long l => new(name, kind, null, null, null, l),
            RegistryValueKind.MultiString when raw is string[] ms => new(name, kind, null, null, ms, null),
            RegistryValueKind.Binary when raw is byte[] b => new(name, kind, null, Convert.ToBase64String(b), null, null),
            _ => null,
        };
    }

    static object? Materialize(RegValueBackup v) => v.Kind switch
    {
        RegistryValueKind.String or RegistryValueKind.ExpandString => v.StringData ?? "",
        RegistryValueKind.DWord => (int)(v.NumberData ?? 0),
        RegistryValueKind.QWord => v.NumberData ?? 0L,
        RegistryValueKind.MultiString => v.MultiData ?? [],
        RegistryValueKind.Binary => v.BinaryBase64 is null ? [] : Convert.FromBase64String(v.BinaryBase64),
        _ => null,
    };

    /// <summary>Gera arquivo .reg valido (Windows Registry Editor Version 5.00).</summary>
    public static string FormatRegFile(IReadOnlyList<RegKeyBackup> keys)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        sb.AppendLine();
        foreach (var k in keys)
        {
            sb.Append('[').Append(k.FullPath).AppendLine("]");
            foreach (var v in k.Values)
            {
                var lhs = string.IsNullOrEmpty(v.Name) ? "@" : $"\"{Escape(v.Name)}\"";
                switch (v.Kind)
                {
                    case RegistryValueKind.String:
                        sb.Append(lhs).Append("=\"").Append(Escape(v.StringData ?? "")).AppendLine("\"");
                        break;
                    case RegistryValueKind.DWord:
                        sb.Append(lhs).Append("=dword:").Append(((uint)(v.NumberData ?? 0)).ToString("x8")).AppendLine();
                        break;
                    case RegistryValueKind.QWord:
                        sb.Append(lhs).Append("=hex(b):").AppendLine(HexBytes(BitConverter.GetBytes(v.NumberData ?? 0L)));
                        break;
                    case RegistryValueKind.ExpandString:
                        sb.Append(lhs).Append("=hex(2):").AppendLine(HexBytes(Encoding.Unicode.GetBytes((v.StringData ?? "") + "\0")));
                        break;
                    case RegistryValueKind.MultiString:
                        var joined = string.Join('\0', v.MultiData ?? []) + "\0\0";
                        sb.Append(lhs).Append("=hex(7):").AppendLine(HexBytes(Encoding.Unicode.GetBytes(joined)));
                        break;
                    case RegistryValueKind.Binary:
                        var bin = v.BinaryBase64 is null ? [] : Convert.FromBase64String(v.BinaryBase64);
                        sb.Append(lhs).Append("=hex:").AppendLine(HexBytes(bin));
                        break;
                }
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    static string HexBytes(byte[] bytes) => string.Join(',', bytes.Select(b => b.ToString("x2")));
}
