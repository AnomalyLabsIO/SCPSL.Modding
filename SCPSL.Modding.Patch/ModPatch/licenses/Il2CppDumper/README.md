# Vendored Il2CppDumper

ModPatch uses the `net6.0` build of c01ns/Il2CppDumper `v108.0` on both supported .NET targets. The release identifies source commit `f763c93da91f8e3b9951365405c5375bcc4a8923`. The published Windows binary targets .NET 8. [Release](https://github.com/c01ns/Il2CppDumper/releases/tag/v108.0) · [Pinned source](https://github.com/c01ns/Il2CppDumper/tree/f763c93da91f8e3b9951365405c5375bcc4a8923) · [MIT license](LICENSE.txt)

| Input or output | SHA-256 |
| --- | --- |
| Published `Il2CppDumper-net8.0.zip` | `4C47399AB14CA7260418BD272B9B94AF36DBAF4FEE34A60BDF05BBD4FE6E7364` |
| GitHub source archive at the pinned commit | `B2F12F244B77370DCE7D494DCBB9290EE9AF6F5B71A2904F4DD42CA6C913F2EC` |
| Vendored `Il2CppDumper.dll` | `22410645DA3087E4B282423D08E6CDF56912D6721EBBC3A1904F725BDB0F812F` |

The vendored DLL was built from the unmodified source archive with .NET SDK 10.0.404.

```powershell
dotnet build Il2CppDumper/Il2CppDumper.csproj -c Release -f net6.0 -p:TargetFrameworks=net6.0 -p:ContinuousIntegrationBuild=true -p:UseSharedCompilation=false -p:NuGetAudit=false
```

The build restores Mono.Cecil 0.11.4 for Il2CppDumper's own command-line exporter. ModPatch calls the parser and method lookup APIs, which run without that dependency.
