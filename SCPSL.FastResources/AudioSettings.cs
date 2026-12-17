using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SCPSL.Modding.Patch;

namespace SCPSL.FastResources;

// The opt-in and the undo record travel together. Digests belong to this
// installation only and never determine which builds are eligible.
internal record AssetChange(string Original, string Prepared, string[] Changed, string? Intermediate = null);

// v1 owns resources, v2 adds facility audio, v3 tracks the split catalog.
internal sealed record AudioReceipt(int Version, bool Enabled, string Original, string Prepared, string[] Changed,
    AssetChange? Facility = null, AssetChange? Loader = null) : AssetChange(Original, Prepared, Changed);

[JsonSerializable(typeof(AudioReceipt))]
internal partial class AudioJson : JsonSerializerContext { }

internal static class AudioSettings
{
    private const string StateFile = "SCPSL.FastResources.json";

    // Called under the player's .modpatch.lock before Unity opens the data file.
    internal static void RefreshIfEnabled(string root)
    {
        try
        {
            Environment.SetEnvironmentVariable("SCPSL_PRELOAD_WIND", null);
            if (File.Exists(Path.Combine(root, StateFile))) Run(root, "refresh");
        }
        catch (Exception ex)
        {
            // An optional optimization must never block startup after an engine update.
            try { Console.Error.WriteLine($"Skipping FastResources. {ex.Message}"); }
            catch (IOException) { }
        }
    }

    internal static string? Run(string root, string action)
    {
        string data = Path.Combine(root, "SCPSL_Data");
        string state = Path.Combine(root, StateFile);
        var receipt = Load(state);
        bool automatic = action == "refresh";
        if (automatic && receipt?.Enabled != true) return null;
        if (action == "restore" && receipt == null)
            return "No changes recorded. Existing background settings were left alone.";

        CheckPath(root);
        CheckPath(data);
        if (action == "restore")
        {
            // Disable refresh first. If interrupted, each file can be either
            // original or prepared and the same receipt can be retried.
            if (receipt!.Enabled) Save(state, receipt with { Enabled = false });
            int restored = Restore(data, AudioProfile.Startup, receipt);
            if (receipt.Loader != null)
                restored += Restore(data, AudioProfile.Loader, receipt.Loader);
            if (receipt.Facility != null)
                restored += Restore(data, AudioProfile.Facility, receipt.Facility);
            File.Delete(state);
            return $"Restored {restored} settings and verified original assets. Automatic updates disabled.";
        }

        // Resolve all files before a manual apply changes any of them. On an
        // automatic refresh an unknown layout should only skip that profile.
        using var startup = Inspect(data, AudioProfile.Startup, action);
        using var loader = Inspect(data, AudioProfile.Loader, action);
        using var shared = Inspect(data, AudioProfile.Facility, action);
        int changed = 0;
        var status = new List<string>();
        var catalog = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scan in new[] { startup, loader, shared })
        {
            if (scan == null) continue;
            var (profile, input, clips, pending) = scan;
            bool facility = profile == AudioProfile.Facility;
            if (!automatic)
            {
                catalog.UnionWith(clips.Select(c => c.Name).Where(AudioProfile.IsStartupClip));
                int extra = clips.Count(c => !AudioProfile.IsStartupClip(c.Name));
                string count = facility ? $"{extra}/{profile.TargetCount - AudioProfile.Startup.TargetCount} facility, {clips.Count - extra} catalog" : $"{clips.Count} catalog";
                status.Add($"{profile.AssetName}: {count}, {pending.Count} pending.");
            }
            if (action == "status") continue;
            try
            {
                void Record(AssetChange change)
                {
                    AudioReceipt updated;
                    if (facility)
                    {
                        // Upgrading an existing v2 file may add more flags to the same asset.
                        // Retain ownership and allow a retry on either side of the file swap.
                        if (receipt!.Facility is { } prior &&
                            (prior.Prepared == change.Original || prior.Intermediate == change.Original))
                            change = new AssetChange(prior.Original, change.Prepared,
                                prior.Changed.Union(change.Changed, StringComparer.Ordinal).ToArray(), change.Original);
                        int version = receipt.Version == 3 || change.Changed.Any(AudioProfile.IsStartupClip) ? 3 : 2;
                        updated = receipt with { Version = version, Enabled = true, Facility = change };
                    }
                    else if (profile == AudioProfile.Loader)
                        updated = receipt! with { Version = 3, Enabled = true, Loader = change };
                    else
                        updated = new AudioReceipt(receipt?.Version ?? 1, true, change.Original, change.Prepared,
                            change.Changed, receipt?.Facility, receipt?.Loader);
                    Save(state, updated);
                    receipt = updated;
                }

                if (pending.Count > 0)
                {
                    Replace(input, pending, null, Record);
                    changed += pending.Count;
                }
                else if (profile == AudioProfile.Startup && receipt?.Enabled != true)
                {
                    // Already-enabled flags belong to the game or another tool.
                    string current = Digest(input);
                    Record(receipt?.Prepared == current ? receipt : new AssetChange(current, current, []));
                }
                if (automatic && facility && clips.Count(c => !c.Preload) == 2)
                    Environment.SetEnvironmentVariable("SCPSL_PRELOAD_WIND", "1");
            }
            catch (Exception ex) when (automatic)
            {
                Console.Error.WriteLine($"Skipping FastResources for {profile.AssetName}. {ex.Message}");
            }
        }

        if (automatic) return null;
        status.Insert(0, $"Catalog: {catalog.Count}/{AudioProfile.Startup.TargetCount} eligible clips.");
        string details = string.Join(" ", status);
        if (action == "status")
            return $"{(receipt?.Enabled == true ? "Automatic updates enabled" : "Automatic updates off")}. {details}";
        if (changed == 0) return $"Already optimized. {details} Automatic updates enabled.";
        return $"FastResources applied {changed} background loading changes. " +
            "Automatic updates enabled. Changes also affect --no-mods.";
    }

    private sealed record Selection(AudioProfile Profile, FileStream Input, List<AudioProfile.Clip> Clips,
        List<AudioProfile.Clip> Pending) : IDisposable
    {
        public void Dispose() => Input.Dispose();
    }

    private static Selection? Inspect(string data, AudioProfile profile, string action)
    {
        string path = Path.Combine(data, profile.AssetName);
        string mediaPath = Path.Combine(data, profile.MediaName);
        if (profile != AudioProfile.Startup && !File.Exists(path)) return null;
        // Some Loader scenes contain no streamed audio at all.
        if (profile == AudioProfile.Loader && !File.Exists(mediaPath)) return null;
        FileStream? input = null;
        try
        {
            input = Open(path);
            CheckPath(mediaPath);
            using var media = File.OpenRead(mediaPath);
            var clips = profile.Resolve(input, media.Length);
            if (clips.Count == 0 && profile == AudioProfile.Startup)
                throw new InvalidDataException("No compatible FastResources clips found.");
            var pending = clips.Where(c => !c.Background).ToList();
            if (action == "apply" && pending.Count > 0)
                PreparedDataFile.OpenForReplacement(path).Dispose();
            return new Selection(profile, input, clips, pending);
        }
        catch (Exception ex)
        {
            input?.Dispose();
            if (action != "refresh") throw;
            Console.Error.WriteLine($"Skipping FastResources for {profile.AssetName}. {ex.Message}");
            return null;
        }
    }

    private static void CheckPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Select a game directory without linked game files or data folders.");
    }

    private static FileStream Open(string path)
    {
        CheckPath(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            PreparedDataFile.BufferSize);
    }

    private static int Restore(string data, AudioProfile profile, AssetChange change)
    {
        using var input = Open(Path.Combine(data, profile.AssetName));
        string current = Digest(input);
        if (current == change.Original) return 0;
        if (current == change.Intermediate)
            change = change with { Prepared = current };
        if (current != change.Prepared)
            throw new InvalidDataException($"Automatic updates disabled. Assets changed since apply. Left {profile.AssetName} untouched.");

        var names = change.Changed.ToHashSet(StringComparer.Ordinal);
        var owned = profile.Resolve(input, null).Where(c => c.Background && names.Contains(c.Name)).ToList();
        if (owned.Count != change.Changed.Length && current != change.Intermediate)
            throw new InvalidDataException("The recorded clip selection no longer matches the asset.");
        Replace(input, owned, change, null);
        return owned.Count;
    }

    private static AudioReceipt? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 65536)
            throw new InvalidDataException("Unexpected FastResources receipt.");
        var receipt = JsonSerializer.Deserialize(File.ReadAllBytes(path), AudioJson.Default.AudioReceipt);
        if (receipt is not ({ Version: 1, Facility: null, Loader: null } or
            { Version: 2, Facility: not null, Loader: null } or { Version: 3, Loader: not null } or
            { Version: 3, Facility: not null }) ||
            receipt.Intermediate != null || receipt.Loader?.Intermediate != null ||
            (receipt.Version < 3 && receipt.Facility?.Intermediate != null) ||
            !Valid(receipt, AudioProfile.Startup) ||
            (receipt.Loader != null && !Valid(receipt.Loader, AudioProfile.Loader)) ||
            (receipt.Facility != null && !Valid(receipt.Facility, AudioProfile.Facility)))
            throw new InvalidDataException("Invalid FastResources receipt.");
        return receipt;
    }

    private static bool Valid(AssetChange change, AudioProfile profile) =>
        change is { Original.Length: 64, Prepared.Length: 64, Changed: not null } &&
        change.Changed.Length <= profile.TargetCount && change.Original.All(char.IsAsciiHexDigit) &&
        change.Prepared.All(char.IsAsciiHexDigit) && change.Changed.All(name => !string.IsNullOrEmpty(name)) &&
        (change.Intermediate == null || change.Intermediate.Length == 64 && change.Intermediate.All(char.IsAsciiHexDigit)) &&
        change.Changed.Distinct(StringComparer.Ordinal).Count() == change.Changed.Length;

    private static void Save(string path, AudioReceipt value)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            JsonSerializer.Serialize(file, value, AudioJson.Default.AudioReceipt);
            file.Flush(flushToDisk: true);
            file.Dispose();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            file.Dispose();
            File.Delete(temp);
        }
    }

    private static string Digest(Stream file)
    {
        file.Position = 0;
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void Replace(FileStream source, List<AudioProfile.Clip> changes, AssetChange? undo, Action<AssetChange>? record)
    {
        string path = source.Name;
        using var guard = PreparedDataFile.OpenForReplacement(path);
        source.Position = 0;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var stage = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, PreparedDataFile.BufferSize);
        try
        {
            // Compute both identities from a single pass over the guarded source.
            using var before = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var after = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[PreparedDataFile.BufferSize];
            changes.Sort(static (a,b) => a.Flag.CompareTo(b.Flag));
            int index = 0;
            int bytes;
            while ((bytes = source.Read(buffer)) != 0)
            {
                before.AppendData(buffer, 0, bytes);
                while (index < changes.Count && changes[index].Flag < source.Position)
                {
                    int pos = checked((int)(changes[index++].Flag - (source.Position - bytes)));
                    if (buffer[pos] != (undo == null ? 0 : 1))
                        throw new InvalidDataException("An audio flag changed while preparing the asset.");
                    buffer[pos] ^= 1;
                }
                after.AppendData(buffer, 0, bytes);
                stage.Write(buffer, 0, bytes);
            }
            stage.Flush(flushToDisk: true);
            string original = Convert.ToHexString(before.GetHashAndReset());
            string expected = Convert.ToHexString(after.GetHashAndReset());
            if (index != changes.Count || Digest(stage) != expected ||
                (undo != null && (undo.Prepared != original || undo.Original != expected)))
                throw new InvalidDataException("Staged FastResources changes failed verification.");

            // Publish undo information first. An interrupted install then has
            // either the original file (safe to retry) or a restorable result.
            record?.Invoke(new AssetChange(original, expected, changes.Select(c => c.Name).ToArray()));
            PreparedDataFile.Install(path, original, stage);
        }
        finally
        {
            stage.Dispose();
            File.Delete(temp);
        }
    }
}
