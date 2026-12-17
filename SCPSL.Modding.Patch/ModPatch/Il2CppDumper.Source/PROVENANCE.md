# Il2CppDumper parser source

Copied from c01ns/Il2CppDumper v108.0, commit
`f763c93da91f8e3b9951365405c5375bcc4a8923`, the exact source pinned by
SCPSL-ModPatch's `licenses/Il2CppDumper/README.md`. The local source archive
was already present in ModPatch's `artifacts/il2cppdumper-v108.0` directory.
The upstream MIT license is retained in `LICENSE.txt`.

Upstream source archive SHA-256 recorded by ModPatch:
`B2F12F244B77370DCE7D494DCBB9290EE9AF6F5B71A2904F4DD42CA6C913F2EC`.
ModPatch's original net6.0 parser DLL SHA-256:
`22410645DA3087E4B282423D08E6CDF56912D6721EBBC3A1904F725BDB0F812F`.

The local project builds the parser for net10.0 so it can be statically included
in the launcher's NativeAOT patch library. It retains the upstream metadata,
executable format, registration search, legacy script generation, and version
support code. The following standalone application files are excluded because
ModPatch's `Il2CppDumperWorker` does not call them:

- `Program.cs`, `Il2CppInspectorBridge.cs` and `Resource1.Designer.cs`.
- `Outputs/DummyAssemblyExporter.cs`.
- `Utils/DummyAssemblyGenerator.cs`, `Utils/MyAssemblyResolver.cs`,
  `Utils/FileDialogNative.cs` and `Utils/OpenFileDialog.cs`.
- The standalone executable's resx, embedded dummy assembly, configuration,
  disassembler scripts and project file.

Those exclusions also remove the standalone exporter's Mono.Cecil dependency;
they do not remove Mono support from ModPatch (its current patch engine is
IL2CPP-only).

Adaptations are limited to:

- `IO/BinaryStream.cs`: replace runtime generic-method construction with
  recursive non-generic record reading. Fixed-array fields in this pinned
  source are exclusively byte and ushort arrays; their generic readers are
  called explicitly. Unsupported future fixed-array field types fail by name.
  The reader caches the ordered fields for each record type and parser version
  so a refined version gets its own field layout during discovery.
- `ILLink.Descriptors.xml`: retain the finite vendored record models, fields,
  attributes, and constructors used by the original reflection-based readers.
  The final NativeAOT consumer must include this descriptor too.
- `Il2Cpp/Metadata.cs`: document descriptor-backed reflection with targeted
  trimming annotations; binary sizing behavior is unchanged.
- `Outputs/StructGenerator.cs` and `DumperJsonContext.cs`: source-generated
  serialization preserves the script JSON field names and formatting.
  Consumers deserialize scripts with `DumperJsonContext.Default.ScriptJson`.

No runtime code emission or runtime generic instantiation remains in the
parser. The customizations are integration changes, not a claim of support for
game builds absent from ModPatch's manifest.
