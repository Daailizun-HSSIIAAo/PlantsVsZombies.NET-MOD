using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

// Shared by the APK extractor and the desktop build script (via Add-Type).
// A successful install records factory hashes, never hashes of player overrides.
#if ANDROID
internal
#else
public
#endif
static class PvZBundleInstaller
{
    private const string Receipt = ".pvz-installed";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static Dictionary<string,string> ReadReceipt(string dir)
    {
        var result = new Dictionary<string,string>(Names);
        string path = Path.Combine(dir, Receipt);
        if (File.Exists(path))
        {
            foreach (string line in File.ReadLines(path))
                if (line.Length > 65 && line[64] == '\t') result[line.Substring(65)] = line.Substring(0, 64);
        }
        return result;
    }

    private static IEnumerable<string> Files(string root)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Refusing to replace a linked directory: " + root);
        foreach (string path in Directory.EnumerateFileSystemEntries(root))
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked bundle entry: " + path);
            if ((attrs & FileAttributes.Directory) != 0)
            {
                foreach (string f in Files(path)) yield return f;
            }
            else yield return path;
        }
    }

    private static void Copy(string src, string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        File.Copy(src, dest, true);
    }

    private static JsonObject Manifest(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            }) as JsonObject;
        }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonObject manifest, string key) =>
        manifest?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool ValidEntry(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 &&
        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    public static bool Complete(string dir)
    {
        var manifest = Manifest(Path.Combine(dir, "mod.json"));
        string entry = Text(manifest, "assembly");
        if (string.IsNullOrWhiteSpace(Text(manifest, "id")) || !ValidEntry(entry) ||
            !File.Exists(Path.Combine(dir, entry))) return false;
        var factory = ReadReceipt(dir);
        if (!factory.ContainsKey("mod.json") || !factory.ContainsKey(entry)) return false;
        foreach (var item in factory)
        {
            string path = Path.Combine(dir, item.Key);
            if (!File.Exists(path)) return false;
            if (item.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(path).Length == 0 || !Names.Equals(item.Value, Hash(path))) return false;
            }
        }
        return true;
    }

    // Keep staging and rollback siblings OUTSIDE Mods so the loader never sees duplicates.
    public static void Install(string source, string destination, string entryDll)
    {
        var release = Manifest(Path.Combine(source, "mod.json"));
        string id = Text(release, "id");
        if (string.IsNullOrWhiteSpace(id) || !ValidEntry(entryDll) || Text(release, "assembly") != entryDll ||
            !File.Exists(Path.Combine(source, entryDll)) || new FileInfo(Path.Combine(source, entryDll)).Length == 0)
            throw new InvalidDataException("Incomplete MOD at " + source);
        destination = Path.GetFullPath(destination);
        string mods = Path.GetDirectoryName(destination);
        string work = Path.Combine(Path.GetDirectoryName(mods), ".pvz-update");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(work);
        string backup = Path.Combine(work, Path.GetFileName(destination) + ".previous");
        if (!Directory.Exists(destination) && Directory.Exists(backup))
            Directory.Move(backup, destination);
        string stage = Path.Combine(work, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var old = ReadReceipt(destination);
            var current = new Dictionary<string,string>(Names);
            var receipt = new List<string>();
            foreach (string file in Files(source))
            {
                string rel = Path.GetRelativePath(source, file);
                if (Names.Equals(rel, Receipt)) continue;
                string hash = Hash(file);
                current.Add(rel, hash);
                receipt.Add(hash + "\t" + rel);
                Copy(file, Path.Combine(stage, rel));
            }
            bool existing = Directory.Exists(destination);
            if (existing)
            {
                foreach (string file in Files(destination))
                {
                    string rel = Path.GetRelativePath(destination, file);
                    if (Names.Equals(rel, Receipt)) continue;
                    bool dll = rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                    if (dll && current.ContainsKey(rel)) continue;
                    // Keep unknown files, previously edited data and all persistent settings.
                    // If an older installation has no receipt, err on the side of keeping its JSON/art.
                    bool config = Names.Equals(Path.GetFileName(rel), "mod_config.ini");
                    if (!config && old.TryGetValue(rel, out var previous) && Names.Equals(previous, Hash(file))) continue;
                    if (Names.Equals(rel, "mod.json"))
                    {
                        var local = Manifest(file);
                        string localId = Text(local, "id");
                        if (!string.IsNullOrWhiteSpace(localId) && !Names.Equals(localId, id))
                            throw new InvalidDataException("Directory belongs to another MOD: " + localId);
                        if (string.IsNullOrWhiteSpace(localId) || Text(local, "assembly") != entryDll)
                        {
                            // An edited or pre-receipt manifest may point at a retired binary.
                            // Keep the original outside Mods and carry user settings into the new manifest.
                            Copy(file, Path.Combine(work, Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".mod.json.bak"));
                            if (local?["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on))
                                release["enabled"] = on;
                            if (local?["order"] is JsonValue order && order.TryGetValue<int>(out var priority))
                                release["order"] = priority;
                            File.WriteAllText(Path.Combine(stage, "mod.json"), release.ToJsonString());
                            continue;
                        }
                    }
                    Copy(file, Path.Combine(stage, rel));
                }
            }
            File.WriteAllLines(Path.Combine(stage, Receipt), receipt);
            if (!Complete(stage)) throw new IOException("Incomplete staged bundle at " + stage);
            if (Directory.Exists(backup))
            {
                // Retain a prior backup recovered from an interrupted transaction.
                Directory.Move(backup, backup + "." + Guid.NewGuid().ToString("N"));
            }
            if (existing) Directory.Move(destination, backup);
            try { Directory.Move(stage, destination); }
            catch
            {
                if (existing && !Directory.Exists(destination)) Directory.Move(backup, destination);
                throw;
            }
            if (existing)
            {
                try { Directory.Delete(backup, true); }
                catch (IOException) { /* A locked old file can remain outside Mods. */ }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }
}
