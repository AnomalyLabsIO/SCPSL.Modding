using System.Buffers.Binary;
using System.Text;

namespace SCPSL.FastResources;

// Unity's stripped, little-endian format 22 Windows player. No path IDs, object
// positions, imported-file digests or Unity patch numbers are part of this profile.
internal sealed class AudioProfile
{
    internal record struct Clip(string Name, long Flag, bool Background, bool Preload);
    private record struct Target(int Channels, bool Preload = true);
    private const int AudioClip = 83, MonoBehaviour = 114;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static readonly AudioProfile Startup = new("resources", LoadTargets());
    // 14.2.9 splits the same catalog across resources and the first two scenes.
    internal static readonly AudioProfile Loader = new("sharedassets1", Startup.targets);
    // The wind loops are present in the menu but must stay unloaded until
    // facility loading starts. The other ten are already preloaded by Unity.
    internal static readonly AudioProfile Facility = new("sharedassets2", new(Startup.targets, StringComparer.Ordinal)
    {
        ["Int Wind"] = new(2, false), ["EXT Wind"] = new(2, false),
        ["theyre here"] = new(2), ["Forget About Your Fears"] = new(2),
        ["Massive Labyrinth"] = new(2), ["00706_SFX"] = new(2),
        ["Doctor Lab"] = new(2), ["Melancholy"] = new(2),
        ["Theta_5_Audio_Log_1_v4_with_bg_chatter"] = new(2),
        ["LightContainment"] = new(2), ["Decont_countdown"] = new(2),
        ["MicroAudioLog"] = new(2)
    });

    private readonly Dictionary<string, Target> targets;
    private readonly byte[] media;
    private readonly int settingsSize;
    internal string AssetName { get; }
    internal string MediaName { get; }
    internal int TargetCount => targets.Count;
    internal static bool IsStartupClip(string name) => Startup.targets.ContainsKey(name);

    private AudioProfile(string stem, Dictionary<string, Target> targets)
    {
        this.targets = targets;
        AssetName = stem + ".assets";
        MediaName = stem + ".resource";
        media = Utf8.GetBytes(MediaName);
        settingsSize = 36 + ((media.Length + 3) & ~3) + 20;
    }

    // One channel count and exact clip name per line. Names alone would also
    // select the shorter mono recording of Ambient1.
    private static Dictionary<string, Target> LoadTargets()
    {
        using var input = new StreamReader(typeof(AudioProfile).Assembly
            .GetManifestResourceStream("SCPSL.FastResources.Clips.txt")!);
        var names = new Dictionary<string, Target>(StringComparer.Ordinal);
        while (input.ReadLine() is { } line)
            names.Add(line[2..], new Target(line[0] - '0'));
        return names;
    }

    internal List<Clip> Resolve(Stream asset, long? mediaSize)
    {
        Span<byte> header = stackalloc byte[48];
        asset.Position = 0;
        asset.ReadExactly(header);
        long data = BinaryPrimitives.ReadInt64BigEndian(header[32..]);
        long end = header.Length + (long)BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
        if (BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 22 || header[16] != 0 ||
            BinaryPrimitives.ReadInt64BigEndian(header[24..]) != asset.Length ||
            end > data || data >= asset.Length || end <= header.Length || end > 64 * 1024 * 1024)
            throw new InvalidDataException($"Unsupported {AssetName} header.");

        using var reader = new BinaryReader(asset, Utf8, leaveOpen: true);
        while (reader.ReadByte() != 0)
            if (asset.Position >= end || asset.Position > header.Length + 128)
                throw new InvalidDataException("Invalid Unity version field.");
        if (reader.ReadInt32() != 19 || reader.ReadByte() != 0)
            throw new InvalidDataException("Expected stripped Windows player assets.");

        int typeCount = reader.ReadInt32();
        if (typeCount <= 0 || typeCount > (end - asset.Position) / 23)
            throw new InvalidDataException("Invalid Unity type table.");
        int[] types = new int[typeCount];
        for (int i = 0; i < types.Length; i++)
        {
            types[i] = reader.ReadInt32();
            // Stripped flag, script index, optional script ID and type identifier.
            asset.Position += 3 + (types[i] == MonoBehaviour ? 16 : 0) + 16;
        }

        int count = reader.ReadInt32();
        asset.Position = (asset.Position + 3) & ~3L;
        if (count <= 0 || count > (end - asset.Position) / 24)
            throw new InvalidDataException("Invalid Unity object table.");
        var objects = new (long Start, uint Size, int Class)[count];
        bool sorted = true;
        for (int i = 0; i < count; i++)
        {
            reader.ReadInt64(); // Path ID, which can change between builds.
            long offset = reader.ReadInt64();
            uint size = reader.ReadUInt32();
            uint type = reader.ReadUInt32();
            if (type >= types.Length || offset < 0 || offset > asset.Length - data - size)
                throw new InvalidDataException("Invalid Unity object range or type.");
            objects[i] = (data + offset, size, types[type]);
            if (i > 0 && objects[i].Start < objects[i - 1].Start) sorted = false;
        }

        // File order may differ from the object table. Refuse overlapping
        // objects rather than changing bytes belonging to a second asset.
        if (!sorted) Array.Sort(objects, static (a, b) => a.Start.CompareTo(b.Start));
        var clips = new Dictionary<string, Clip>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        long previous = data;
        foreach (var (start, size, type) in objects)
        {
            if (start < previous)
                throw new InvalidDataException("Overlapping Unity objects.");
            previous = start + size;
            if (type != AudioClip) continue;

            asset.Position = start;
            int length = reader.ReadInt32();
            if (length < 0 || length > 4096 || (uint)((length + 7) & ~3) > size)
                throw new InvalidDataException("Invalid AudioClip name.");
            string name = Utf8.GetString(reader.ReadBytes(length));
            if (!targets.TryGetValue(name, out var target)) continue;
            long fields = start + ((length + 7) & ~3);
            if (previous - fields != settingsSize)
                throw new InvalidDataException($"Unsupported AudioClip layout for '{name}'.");
            asset.Position = fields;
            if (ReadSettings(reader, name, target, mediaSize) is { } clip && !clips.TryAdd(name, clip))
                ambiguous.Add(name);
        }
        foreach (string name in ambiguous) clips.Remove(name);
        return clips.Values.ToList();
    }

    private Clip? ReadSettings(BinaryReader reader, string name, Target target, long? mediaSize)
    {
        long fields = reader.BaseStream.Position;
        Span<byte> clip = stackalloc byte[settingsSize];
        reader.BaseStream.ReadExactly(clip);
        float duration = BinaryPrimitives.ReadSingleLittleEndian(clip[16..]);
        if (!float.IsFinite(duration) || duration < 0 || clip[28] > 1 || clip[29] > 1)
            throw new InvalidDataException($"Invalid AudioClip settings for '{name}'.");

        // Only Decompress On Load Vorbis clips with the expected import policy.
        if (BinaryPrimitives.ReadInt32LittleEndian(clip) != 0 || (clip[28] == 1) != target.Preload ||
            BinaryPrimitives.ReadInt32LittleEndian(clip[4..]) != target.Channels || duration < 5 ||
            BinaryPrimitives.ReadInt32LittleEndian(clip[^4..]) != 1)
            return null;

        long offset = BinaryPrimitives.ReadInt64LittleEndian(clip[^20..]);
        long size = BinaryPrimitives.ReadInt64LittleEndian(clip[^12..]);
        if (BinaryPrimitives.ReadInt32LittleEndian(clip[32..]) != media.Length ||
            !clip.Slice(36, media.Length).SequenceEqual(media) ||
            offset < 0 || size <= 0 || (mediaSize.HasValue && offset > mediaSize.Value - size))
            throw new InvalidDataException($"Invalid AudioClip stream for '{name}'.");
        return new Clip(name, fields + 29, clip[29] == 1, target.Preload);
    }
}
