using Il2CppDumper;
using SCPSL_ModPatch.PatchUtils;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace SCPSL_ModPatch.IL2Cpp
{
    internal class Il2cppManager
    {
        public const string IL2CPP_LOAD_ERROR_MESSAGE = "The IL2CPP game files could not be loaded.\r\n" +
            "Check the game folder and initial patch profile.";

        Il2Cpp? _il2Cpp;
        Metadata? _metadata;
        internal byte[] AssemblyData { get; }
        ScriptJson? _scriptJson;
        Dictionary<string, ScriptMethod>? _methodsDictionary;
        Dictionary<string, IReadOnlyCollection<ulong>>? _methodAddresses;
        NativeMethodMap? _nativeMethodMap;
        readonly bool _interactive;
        public string OriginalAssemblySha256 { get; }
        public bool IsIl2cppLoaded { get => _il2Cpp != null; }
        public Il2Cpp IL2CPP
        {
            get
            {
                if (_il2Cpp == null)
                    throw new NullReferenceException("IL2CPP is not loaded or not loaded properly.");
                return _il2Cpp;
            }
        }
        public Metadata Metadata
        {
            get
            {
                if (_metadata == null)
                    throw new InvalidOperationException("Metadata is not loaded or not loaded properly.");
                return _metadata;
            }
        }
        public ScriptJson ScriptJson
        {
            get
            {
                if (_scriptJson == null)
                    throw new NullReferenceException("ScriptJson is not loaded or not loaded properly.");
                return _scriptJson;
            }
        }

        public IReadOnlyDictionary<string, ScriptMethod> MethodsDictionary
        {
            get
            {
                if (_methodsDictionary == null)
                    throw new NullReferenceException("MethodsDictionary is not loaded or not loaded properly.");
                return _methodsDictionary;
            }
        }

        public Il2cppManager(byte[] gameAssemblyData, bool interactive = true)
        {
            AssemblyData = gameAssemblyData;
            _interactive = interactive;
            OriginalAssemblySha256 = Convert.ToHexString(SHA256.HashData(gameAssemblyData));
        }

        internal void LoadIl2cpp(byte[] parserMetadata, HashSet<string>? requestedMethods)
        {
            byte[] gameAssemblyData = AssemblyData;
            byte[] originalHash = XxHash128.Hash(gameAssemblyData);
            _il2Cpp = null;
            _metadata = null;
            _scriptJson = null;
            _methodsDictionary = null;
            _methodAddresses = null;
            InvalidateNativeMethodMap();

            try
            {
                Il2CppDumperWorker.Init(gameAssemblyData, parserMetadata, new Config(), out _metadata, out _il2Cpp, _interactive);
                if (_metadata.Version == 39)
                {
                    Console.WriteLine("Mapping IL2CPP metadata v39 methods...");
                    _scriptJson = V39MethodMap.Create(_metadata, _il2Cpp, gameAssemblyData, requestedMethods);
                    Console.WriteLine($"Retained {_scriptJson.ScriptMethod.Count} native methods.");
                }
            }
            catch (Exception ex) when (ex is not FileIsProtectedException)
            {
                _il2Cpp = null;
                throw new Il2cppInitException($"{IL2CPP_LOAD_ERROR_MESSAGE}{Environment.NewLine}{ex.Message}");
            }

            byte[] finalHash = XxHash128.Hash(gameAssemblyData);

            bool isHashTheSame = originalHash.SequenceEqual(finalHash);
            if (!isHashTheSame)
            {
                throw new Exception("The hash isn't the same. Looks like Il2cppDumper modified the GameAssembly data.");
            }
        }

        public void LoadMethods()
        {
            if (_metadata?.Version != 39)
                LoadLegacyDump();

            _methodsDictionary = new Dictionary<string, ScriptMethod>(StringComparer.Ordinal);
            _methodAddresses = new Dictionary<string, IReadOnlyCollection<ulong>>(StringComparer.Ordinal);
            foreach (ScriptMethod method in ScriptJson.ScriptMethod)
            {
                _methodsDictionary.TryAdd(method.Name, method);
                AddMethodAddress(method);
            }
        }

        private void LoadLegacyDump()
        {
            string directory = Path.Combine(Path.GetTempPath(), "SCPSL-ModPatch", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Il2CppDumperWorker.Dump(Metadata, IL2CPP, directory + Path.DirectorySeparatorChar);
                using var stream = File.OpenRead(Path.Combine(directory, "script.json"));
                _scriptJson = System.Text.Json.JsonSerializer.Deserialize(stream, DumperJsonContext.Default.ScriptJson)
                    ?? throw new InvalidDataException("Couldn't deserialize the IL2CPP method dump.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private void AddMethodAddress(ScriptMethod method)
        {
            if (!_methodAddresses!.TryGetValue(method.Name, out IReadOnlyCollection<ulong>? addresses))
                _methodAddresses.Add(method.Name, new ulong[] { method.Address });
            else if (addresses is HashSet<ulong> distinctAddresses)
                distinctAddresses.Add(method.Address);
            else if (!addresses.Contains(method.Address))
                _methodAddresses[method.Name] = new HashSet<ulong>(addresses) { method.Address };
        }

        /// <summary>
        /// Gets distinct native addresses without discarding ambiguous method names.
        /// </summary>
        internal IReadOnlyCollection<ulong> GetDistinctMethodAddresses(string methodName)
        {
            if (_methodAddresses!.TryGetValue(methodName, out IReadOnlyCollection<ulong>? addresses))
                return addresses;
            return Array.Empty<ulong>();
        }

        /// <summary>
        /// Reuses native ranges only while the supplied image is unchanged.
        /// </summary>
        internal NativeMethodMap GetNativeMethodMap(byte[] image)
        {
            // PatchSession owns the buffer and invalidates its map before the first write.
            if (!ReferenceEquals(image, AssemblyData))
                return new NativeMethodMap(image);
            return _nativeMethodMap ??= new NativeMethodMap(image);
        }

        /// <summary>
        /// Discards native ranges before changing the loaded image.
        /// </summary>
        internal void InvalidateNativeMethodMap()
        {
            _nativeMethodMap = null;
        }
    }
}
