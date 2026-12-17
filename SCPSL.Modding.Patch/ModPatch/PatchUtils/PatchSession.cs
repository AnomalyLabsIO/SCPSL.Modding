using SCPSL_ModPatch.IL2Cpp;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SCPSL_ModPatch.PatchUtils
{
    /// <summary>
    /// Loads and verifies a patch configuration for the original game files.
    /// </summary>
    internal sealed record PatchSession(Patcher Patcher, string OriginalAssemblySha256, string MetadataSha256, GameVersion? Version)
    {
        internal static PatchSession Load(string path, FileStream assembly, FileStream metadata, PatchInfo info,
            VersionRangeInfo? existing = null)
        {
            assembly.Position = 0;
            byte[] image = GC.AllocateUninitializedArray<byte>(checked((int)assembly.Length));
            assembly.ReadExactly(image);
            var manager = new Il2cppManager(image, interactive: false);
            string sha256 = manager.OriginalAssemblySha256;
            var specific = existing ?? PatchTargetResolver.ResolveHash(info, sha256);
            string? unity = specific == null ? ReadUnityVersion(Path.GetDirectoryName(path)!) : null;
            var candidates = specific == null ? GetUnityCandidates(info, unity) : new[] { specific };
            var bootstrap = ResolveBootstrap(candidates)
                ?? throw new InvalidDataException($"Cannot select one metadata layout for Unity {unity ?? "(unknown)"}. Check UnityPlayer.dll and the available patch profiles.");

            // The version word on disk is unreliable. Only a profile selects the layout.
            byte[] data = ParserMetadata.Read(metadata, bootstrap.metadataVersion);
            string digest = PatchTargetResolver.ComputeSha256(data);
            manager.LoadIl2cpp(data, bootstrap.metadataVersion == 39 ? RequestedMethods(candidates) : null);
            manager.LoadMethods();

            var readers = new Dictionary<VersionRangeInfo, Patcher>();
            Patcher Reader(VersionRangeInfo profile)
            {
                if (!readers.TryGetValue(profile, out var reader))
                    readers.Add(profile, reader = new Patcher(manager, profile, interactive: false));
                return reader;
            }

            VersionRangeInfo target;
            GameVersion? version;
            if (specific == null)
            {
                (target, version) = ResolveDetectedTarget(info, sha256, candidates, p => Reader(p).ReadVersion());
                // A shared reader may have been evaluated on another profile in the group.
                if (!readers.ContainsKey(target) && !Nullable.Equals(version, Reader(target).ReadVersion()))
                    throw new InvalidDataException("The selected profile disagrees with the detected game version.");
            }
            else
            {
                target = specific;
                version = Reader(target).ReadVersion();
            }
            if (existing == null && !ReferenceEquals(PatchTargetResolver.Resolve(info, sha256, GetNumericVersion(version)), target))
                throw new InvalidDataException("The patch target changed after validating the native version.");

            return new PatchSession(Reader(target), sha256, digest, version);
        }

        private static HashSet<string> RequestedMethods(VersionRangeInfo[] candidates)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var profile in candidates)
            {
                if (profile.methods.gameVersionMethod is { } reader) names.Add(reader.name);
                foreach (var method in profile.methods.patchMethods)
                {
                    names.Add(method.name);
                    if (!string.IsNullOrEmpty(method.patchifnotexists)) names.Add(method.patchifnotexists);
                }
            }
            return names;
        }

        private static Version? GetNumericVersion(GameVersion? version)
        {
            if (!version.HasValue)
                return null;
            return new Version(version.Value.major, version.Value.minor, version.Value.revision);
        }

        /// <summary>
        /// Gets the Unity version from the game player library.
        /// </summary>
        internal static string? ReadUnityVersion(string gamePath)
        {
            string playerPath = Path.Combine(gamePath, "UnityPlayer.dll");
            if (!File.Exists(playerPath))
                return null;
            return ParseUnityVersion(FileVersionInfo.GetVersionInfo(playerPath).ProductVersion);
        }

        /// <summary>
        /// Preserves either Unity's release label or its numeric Windows resource version.
        /// The fourth numeric component is a build identifier, not an f/b release number.
        /// </summary>
        internal static string? ParseUnityVersion(string? productVersion)
        {
            string version = Regex.Match(productVersion ?? string.Empty,
                @"^\d+\.\d+\.\d+(?:[abfp]\d+|\.\d+)?(?=$|[^0-9A-Za-z.])").Value;
            return version.Length == 0 ? null : version;
        }

        private static bool MatchesUnityVersion(string launcherPath, string unityVersion)
        {
            bool numeric = Regex.IsMatch(unityVersion, @"^\d+\.\d+\.\d+(?:\.\d+)?$");
            string numericPrefix = string.Join(".", unityVersion.Split('.').Take(3));
            return launcherPath.Replace('\\', '/').Split('/').Any(component =>
                numeric ? ParseUnityVersion(component) is string version &&
                    Regex.Match(version, @"^\d+\.\d+\.\d+").Value == numericPrefix
                    : component == unityVersion);
        }

        internal static VersionRangeInfo[] GetUnityCandidates(PatchInfo info, string? unityVersion)
        {
            // Unity identifies parser candidates, never the final game target or launcher.
            var profiles = info.versionRanges.Where(target => target.gameAssemblySha256 == null).ToArray();
            if (string.IsNullOrEmpty(unityVersion)) return profiles;
            var exact = profiles.Where(target => MatchesUnityVersion(target.cleanLauncherPath, unityVersion)).ToArray();
            if (exact.Length > 0) return exact;

            // A new Unity patch release can share a parser. Still require a unique layout,
            // matching native game version, and every configured method check.
            string series = string.Join(".", unityVersion.Split('.').Take(2)) + ".";
            return profiles.Where(target => target.cleanLauncherPath.Replace('\\', '/').Split('/')
                .Any(component => ParseUnityVersion(component)?.StartsWith(series, StringComparison.Ordinal) == true)).ToArray();
        }

        private static VersionRangeInfo? ResolveBootstrap(VersionRangeInfo[] candidates)
        {
            if (candidates.Length == 0 || candidates.Any(p => p.metadataVersion != candidates[0].metadataVersion))
                return null;
            return candidates[0];
        }

        private static (string Name, bool Auto, int Major, int Minor, int Revision, int Type, bool DemoTypes)? ReaderIdentity(VersionRangeInfo target)
        {
            GameVersionMethodInfo? reader = target.methods.gameVersionMethod;
            if (reader == null)
                return null;
            // Auto-discovered offsets are mutable results, not reader configuration.
            return (reader.name, reader.autoFindOffsets,
                reader.autoFindOffsets ? 0 : reader.majorOffset,
                reader.autoFindOffsets ? 0 : reader.minorOffset,
                reader.autoFindOffsets ? 0 : reader.revisionOffset,
                reader.autoFindOffsets ? 0 : reader.typeOffset, reader.hasDemoBuildTypes);
        }

        /// <summary>
        /// Accepts only a native identity read by the configuration of its resolved target.
        /// Multiple self-consistent identities are a real ambiguity, not a profile-order tie.
        /// </summary>
        internal static (VersionRangeInfo Target, GameVersion? Version) ResolveDetectedTarget(PatchInfo info, string originalSha256,
            IEnumerable<VersionRangeInfo> parserCandidates, Func<VersionRangeInfo, GameVersion?> readVersion)
        {
            VersionRangeInfo? hashTarget = PatchTargetResolver.ResolveHash(info, originalSha256);
            if (hashTarget != null)
                return (hashTarget, readVersion(hashTarget));
            VersionRangeInfo[] candidates = parserCandidates.ToArray();
            VersionRangeInfo? selected = null;
            GameVersion? detected = null;
            var groups = candidates.GroupBy(ReaderIdentity).Where(group => group.Key != null).ToArray();
            foreach (var readers in groups)
            {
                GameVersion? version;
                try
                {
                    version = readVersion(readers.First());
                }
                catch (Exception error) when (error is GameVersionNotFoundException or IndexOutOfRangeException or InvalidDataException)
                {
                    if (groups.Length == 1) throw;
                    // A reader for another native layout is not evidence of this game version.
                    continue;
                }
                if (!version.HasValue)
                    continue;
                VersionRangeInfo? target = PatchTargetResolver.ResolveOrDefault(info, originalSha256, GetNumericVersion(version));
                if (target == null || !candidates.Contains(target) || ReaderIdentity(target) != readers.Key)
                    continue;
                if (selected != null)
                    throw new InvalidDataException("Native version readers identify multiple patch targets.");
                selected = target;
                detected = version;
            }
            if (selected == null)
                throw new InvalidDataException("No native version reader identifies a matching patch target.");
            return (selected, detected);
        }
    }
}
