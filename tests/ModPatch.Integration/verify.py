"""Exercise the published native patch export against disposable real 15.0 files.

No game code is executed. The optional oracle runs the original ModPatch CLI on
another copy. All fixtures and evidence remain under build/ModPatch Integration.
"""
from __future__ import annotations

import argparse
import ctypes as c
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import uuid

ROOT = Path(__file__).resolve().parents[2]
ASSEMBLY = "GameAssembly.dll"
METADATA = "SCPSL_Data/il2cpp_data/Metadata/global-metadata.dat"
BUNDLE = "SCPSL_Data/globalgamemanagers"
FILES = (ASSEMBLY, METADATA, BUNDLE, "SCPSL.exe", "UnityPlayer.dll")
RECEIPT = "SCPSL_MODPATCH"
OLD_RECEIPT = "SCPSL_MODDING_PATCH"


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def manifest(path: Path) -> dict:
    # Remove comments without altering quoted URLs, escapes or comment markers.
    tokens = r'"(?:\\.|[^"\\])*"|//[^\r\n]*|/\*.*?\*/'
    text = path.read_text(encoding="utf-8-sig")
    return json.loads(re.sub(tokens, lambda m: m[0] if m[0].startswith('"') else " ", text, flags=re.S))


def kernel_api(name, result, *arguments):
    fn = getattr(c.WinDLL("kernel32", use_last_error=True), name)
    fn.restype, fn.argtypes = result, arguments
    return fn


def process_version(name):
    # NativeAOT updates the Windows process environment after Python caches os.environ.
    read = kernel_api("GetEnvironmentVariableW", c.c_uint32, c.c_wchar_p, c.c_wchar_p, c.c_uint32)
    value = c.create_unicode_buffer(64)
    length = read(name, value, len(value))
    return value.value if 0 < length < len(value) else None


def resource(path: Path, name: str | int) -> bytes | None:
    ptr = c.c_void_p
    load = kernel_api("LoadLibraryExW", ptr, c.c_wchar_p, ptr, c.c_uint32)
    find = kernel_api("FindResourceW", ptr, ptr, ptr, ptr)
    size = kernel_api("SizeofResource", c.c_uint32, ptr, ptr)
    get = kernel_api("LoadResource", ptr, ptr, ptr)
    lock = kernel_api("LockResource", ptr, ptr)
    free = kernel_api("FreeLibrary", c.c_int, ptr)
    module = load(str(path.resolve()), None, 0x22)  # Data/resources only, no DLL entry point.
    if not module:
        raise c.WinError(c.get_last_error())
    try:
        key = c.cast(c.c_wchar_p(name), ptr) if isinstance(name, str) else name
        entry = find(module, key, 10)
        if not entry:
            if c.get_last_error() in (1812, 1813, 1814, 1815):
                return None
            raise c.WinError(c.get_last_error())
        address = lock(get(module, entry))
        if not address:
            raise c.WinError(c.get_last_error())
        return c.string_at(address, size(module, entry))
    finally:
        free(module)


def pe_sections(image: bytes):
    pe = struct.unpack_from("<I", image, 0x3C)[0]
    if image[pe:pe + 4] != b"PE\0\0":
        raise ValueError("Fixture is not PE")
    count = struct.unpack_from("<H", image, pe + 6)[0]
    optional = pe + 24
    optional_size = struct.unpack_from("<H", image, pe + 20)[0]
    sections = []
    for index in range(count):
        offset = optional + optional_size + index * 40
        name = image[offset:offset + 8].rstrip(b"\0").decode("ascii")
        length, start = struct.unpack_from("<II", image, offset + 16)
        flags = struct.unpack_from("<I", image, offset + 36)[0]
        sections.append((name, start, length, flags))
    return optional, sections


def put_receipt(path: Path, name: str, receipt: dict):
    image = path.read_bytes()
    optional, sections = pe_sections(image)
    raw_end = max(start + length for _, start, length, _ in sections)
    overlay = image[raw_end:]
    directory_base = optional + (112 if struct.unpack_from("<H", image, optional)[0] == 0x20B else 96)
    certificate, certificate_size = struct.unpack_from("<II", image, directory_base + 32)
    if certificate_size and not raw_end <= certificate <= len(image) - certificate_size:
        raise ValueError("Fixture certificate does not reside in its overlay")
    payload = json.dumps(receipt, separators=(",", ":")).encode()
    begin = kernel_api("BeginUpdateResourceW", c.c_void_p, c.c_wchar_p, c.c_int)
    update = kernel_api("UpdateResourceW", c.c_int, c.c_void_p, c.c_void_p,
                        c.c_wchar_p, c.c_ushort, c.c_void_p, c.c_uint32)
    end = kernel_api("EndUpdateResourceW", c.c_int, c.c_void_p, c.c_int)
    handle = begin(str(path), 0)
    if not handle:
        raise c.WinError(c.get_last_error())
    if not update(handle, 10, name, 0, c.c_char_p(payload), len(payload)):
        error = c.get_last_error()
        end(handle, 1)
        raise c.WinError(error)
    if not end(handle, 0):
        raise c.WinError(c.get_last_error())
    result = path.read_bytes()
    new_optional, new_sections = pe_sections(result)
    new_end = max(start + length for _, start, length, _ in new_sections)
    result = bytearray(result[:new_end] + overlay)
    if certificate_size:
        new_directory_base = new_optional + (directory_base - optional)
        struct.pack_into("<II", result, new_directory_base + 32,
                         new_end + certificate - raw_end, certificate_size)
    path.write_bytes(result)
    if resource(path, name) != payload:
        raise AssertionError("Receipt fixture failed readback")


class Checks:
    def __init__(self, directory: Path):
        self.directory, self.passed, self.failed = directory, 0, 0
        self.log = (directory / "checks.jsonl").open("w", encoding="utf-8")

    def check(self, name, condition, detail=None):
        record = {"check": name, "passed": bool(condition), "detail": detail}
        self.log.write(json.dumps(record) + "\n")
        self.log.flush()
        print(json.dumps(record), flush=True)
        if not condition:
            self.failed += 1
            raise AssertionError(name)
        self.passed += 1


def seed(destination: Path, backup: Path, unity: Path):
    destination.mkdir()
    for name in FILES:
        source = unity if name == "UnityPlayer.dll" else backup / name
        output = destination / name
        output.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, output)


def file_hashes(game: Path):
    return {name: digest(game / name) for name in FILES}


def verify_patches(checks, game, original, profile, manifest_hash, base_hash):
    payload = resource(game / ASSEMBLY, RECEIPT)
    checks.check(game.name + ": full ModPatch receipt exists", payload is not None)
    receipt = json.loads(payload)
    parser_data = bytearray((game / METADATA).read_bytes())
    struct.pack_into("<I", parser_data, 4, profile["metadataVersion"])
    checks.check(game.name + ": receipt matches profile-normalized metadata",
                 receipt["parserMetadataSha256"].lower() == hashlib.sha256(parser_data).hexdigest())
    (checks.directory / (game.name + "-receipt.json")).write_text(json.dumps(receipt, indent=2), encoding="utf-8")
    checks.check(game.name + ": receipt identifies embedded manifest and inputs",
                 receipt["schemaVersion"] == 1 and receipt["patchInfoSha256"].lower() == manifest_hash
                 and receipt["baseDllSha256"].lower() == base_hash and receipt["gameVersion"] == "15.0.0"
                 and receipt["metadataVersion"] == profile["metadataVersion"]
                 and receipt["profile"] == profile["versionRange"])
    writes = [(group["method"], write) for group in receipt["patches"] for write in group["writes"]]
    definitions = profile["methods"]["patchMethods"]
    indexed = {write["patchMethodIndex"]: (method, write) for method, write in writes if "patchMethodIndex" in write}
    checks.check(game.name + ": all five configured writes and build override recorded",
                 len(definitions) == 5 and len(writes) == 6 and len(indexed) == 5
                 and set(indexed) == set(range(len(definitions))))
    for index, definition in enumerate(definitions):
        method, write = indexed[index]
        patch = bytes.fromhex(definition["patchData"].replace("[RET]", "C3").replace("[NOP]", "90").replace("-", ""))
        expected = patch.ljust(definition.get("patchSize", len(patch)), b"\x90")
        checks.check(game.name + f": configured write {index} matches manifest",
                     method == definition["name"] and bytes.fromhex(write["afterHex"]) == expected)
    overrides = [(method, write) for method, write in writes if write.get("source") == "buildTypeOverride"]
    checks.check(game.name + ": manifest build override recorded",
                 len(overrides) == 1 and overrides[0][0] == profile["methods"]["gameVersionMethod"]["name"]
                 and bytes.fromhex(overrides[0][1]["afterHex"]) == bytes([profile["buildTypeOverride"]]))
    actual = (game / ASSEMBLY).read_bytes()
    expected = bytearray(original)
    for _, write in writes:
        offset = write["fileOffset"]
        before, after = bytes.fromhex(write["beforeHex"]), bytes.fromhex(write["afterHex"])
        checks.check(game.name + f": recorded native range {offset:x} verified",
                     len(before) == len(after) and original[offset:offset + len(before)] == before
                     and actual[offset:offset + len(after)] == after)
        expected[offset:offset + len(after)] = after
    _, sections = pe_sections(original)
    _, finished_sections = pe_sections(actual)
    checks.check(game.name + ": native executable code changed", any(
        actual[start:start + length] != original[start:start + length]
        for _, start, length, flags in sections if flags & 0x20000000))
    for name, start, length, flags in sections:
        if not flags & 0x20000000:
            continue
        finished = [section for section in finished_sections if section[0] == name]
        checks.check(game.name + ": executable section contains exactly recorded patches: " + name,
                     len(finished) == 1 and finished[0][1:3] == (start, length)
                     and actual[start:start + length] == expected[start:start + length])
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dll", required=True, type=Path, help="Published win-x64 NativeAOT patch DLL")
    parser.add_argument("--previous-dll", type=Path, help="Optional previous release with the same embedded manifest")
    parser.add_argument("--manifest", required=True, type=Path, help="Exact source manifest embedded in the DLL")
    parser.add_argument("--backup", required=True, type=Path, help="Clean fixture directory, including original SCPSL.exe")
    parser.add_argument("--unity-player", required=True, type=Path, help="Matching original UnityPlayer.dll (read only)")
    parser.add_argument("--oracle", type=Path, help="Optional original ModPatch executable for code/data equivalence")
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("The native ABI and PE resources require Windows")
    for name in ("dll", "previous_dll", "manifest", "backup", "unity_player", "oracle"):
        if getattr(args, name) is not None:
            setattr(args, name, getattr(args, name).resolve(strict=True))
    run = ROOT / "build" / "ModPatch Integration" / (datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ") + "-" + uuid.uuid4().hex[:8])
    run.mkdir(parents=True)
    checks = Checks(run)
    inputs = [args.dll, args.manifest, args.unity_player, *(args.backup / name for name in FILES if name != "UnityPlayer.dll")]
    if args.previous_dll:
        inputs.append(args.previous_dll)
    baseline = {str(path): digest(path) for path in inputs}
    (run / "inputs.json").write_text(json.dumps(baseline, indent=2), encoding="utf-8")
    try:
        profiles = [profile for profile in manifest(args.manifest)["versionRanges"] if profile.get("version") == "15.0.0"]
        checks.check("fixture has one 15.0 profile", len(profiles) == 1)
        profile = profiles[0]
        tools = run / "native"
        tools.mkdir()
        native = tools / args.dll.name
        shutil.copyfile(args.dll, native)
        def load_export(path):
            export = c.CDLL(str(path)).SCPSL_Modding_PrepareGameV1
            export.argtypes, export.restype = (c.c_wchar_p, c.c_wchar_p, c.c_uint32), c.c_int
            return export

        def invoke(game, success=True, prepare=load_export(native)):
            for key in ("SCPSL_GAME_VERSION", "SCPSL_METADATA_VERSION"):
                os.environ[key] = "unresolved"
            error = c.create_unicode_buffer(4096)
            # Holding the files open prevents replacement on Windows.
            with (game / METADATA).open("rb"), (game / BUNDLE).open("rb"):
                status = prepare(str(game), error, len(error))
            checks.check(game.name + ": native export " + ("succeeded" if success else "rejected invalid input"),
                         (status == 0 and not error.value) if success else (status != 0 and bool(error.value)),
                         {"status": status, "error": error.value})
            versions = (process_version("SCPSL_GAME_VERSION"), process_version("SCPSL_METADATA_VERSION"))
            expected = (profile["version"], str(profile["metadataVersion"])) if success else ("unresolved", "unresolved")
            checks.check(game.name + ": version handoff follows successful preparation", versions == expected, versions)

        game = run / "first"
        seed(game, args.backup, args.unity_player)
        original = (game / ASSEMBLY).read_bytes()
        metadata_original = (game / METADATA).read_bytes()
        bundle_original = (game / BUNDLE).read_bytes()
        version_field = struct.pack("<I", 6) + b"15.0.0"
        checks.check("fixture has one serialized bundle version", bundle_original.count(version_field) == 1)
        # A stale PlayerSettings value must remain unchanged and never override the receipt.
        stale_bundle = bundle_original.replace(version_field, struct.pack("<I", 6) + b"14.2.9")
        (game / BUNDLE).write_bytes(stale_bundle)
        untouched = {name: digest(game / name) for name in ("SCPSL.exe", "UnityPlayer.dll")}
        checks.check("native DLL has no external manifest beside it", sorted(path.name for path in tools.iterdir()) == [native.name])
        stage = game / (ASSEMBLY + ".scpsl-modding.tmp")
        stage.write_bytes(b"interrupted installation")
        with (game / ASSEMBLY).open("rb"):
            invoke(game, success=False)
        checks.check("blocked install discards stale stage and preserves the input",
                     not stage.exists() and (game / ASSEMBLY).read_bytes() == original)
        invoke(game)
        full_receipt = verify_patches(checks, game, original, profile, baseline[str(args.manifest)], hashlib.sha256(original).hexdigest())
        checks.check("original metadata preserved", (game / METADATA).read_bytes() == metadata_original)
        checks.check("stale bundle version left intact", (game / BUNDLE).read_bytes() == stale_bundle)
        checks.check("player and UnityPlayer remain unchanged", all(digest(game / name) == value for name, value in untouched.items()))
        warm = file_hashes(game)
        times = {name: (game / name).stat().st_mtime_ns for name in FILES}
        invoke(game)
        checks.check("warm call preserves all files and write times", file_hashes(game) == warm and
                     times == {name: (game / name).stat().st_mtime_ns for name in FILES})
        if args.previous_dll:
            previous_dll = run / "previous.dll"
            shutil.copyfile(args.previous_dll, previous_dll)
            previous_export = load_export(previous_dll)
            with (game / ASSEMBLY).open("rb"):
                invoke(game, prepare=previous_export)
            checks.check("previous release accepts new receipt without changing files", file_hashes(game) == warm)

        # Exercise the fallbacks without changing the evidence from first preparation.
        with tempfile.TemporaryDirectory(dir=run) as scratch:
            changed = Path(scratch) / "metadata-change"
            seed(changed, game, args.unity_player)
            for label, data, success in (
                ("irrelevant version word", metadata_original[:4] + b"\xff" * 4 + metadata_original[8:], True),
                ("changed digest with valid layout", metadata_original + b"\0" * 8, True),
                ("truncated table after successful patch", metadata_original[:512], False),
            ):
                (changed / METADATA).write_bytes(data)
                before = file_hashes(changed)
                with (changed / ASSEMBLY).open("rb"):
                    invoke(changed, success=success)
                checks.check(label + " preserves all inputs", before == file_hashes(changed))

            (changed / METADATA).write_bytes(metadata_original)
            old_receipt = dict(full_receipt)
            del old_receipt["parserMetadataSha256"]
            put_receipt(changed / ASSEMBLY, RECEIPT, old_receipt)
            before = file_hashes(changed)
            invoke(changed)
            checks.check("schema-1 receipt without a digest is validated in place", before == file_hashes(changed))

            # The recorded prefix still matches the file but omits part of the configured write.
            narrow = json.loads(resource(game / ASSEMBLY, RECEIPT))
            write = next(w for group in narrow["patches"] for w in group["writes"]
                         if "patchMethodIndex" in w and len(w["afterHex"]) > 2)
            for field in ("beforeHex", "afterHex"):
                write[field] = write[field][:-2]
            put_receipt(changed / ASSEMBLY, RECEIPT, narrow)
            before = file_hashes(changed)
            invoke(changed, success=False)
            checks.check("shortened indexed receipt rejected without writes", before == file_hashes(changed))

            # Start with a fresh DLL and an unrecognized version word. Ignore the word in
            # the parser copy and keep the game's original bytes on disk.
            shutil.copyfile(args.backup / ASSEMBLY, changed / ASSEMBLY)
            other_header = metadata_original[:4] + b"\xff" * 4 + metadata_original[8:]
            (changed / METADATA).write_bytes(other_header)
            invoke(changed)
            checks.check("raw version word does not affect a fresh patch",
                         (changed / METADATA).read_bytes() == other_header and digest(changed / ASSEMBLY) == warm[ASSEMBLY])

        expected_metadata = bytearray(metadata_original)
        struct.pack_into("<I", expected_metadata, 4, profile["metadataVersion"])
        for revision in (1, 2):
            migrated = run / f"migration-v{revision}"
            seed(migrated, args.backup, args.unity_player)
            put_receipt(migrated / ASSEMBLY, OLD_RECEIPT,
                        {"schemaVersion": 1, "recipe": f"scpsl-15.0-data-v{revision}",
                         "metadataVersion": 39, "bundleVersion": "15.0.0"})
            # Match the old player's already-normalized metadata and unchanged code.
            (migrated / METADATA).write_bytes(expected_metadata)
            historical = resource(migrated / ASSEMBLY, OLD_RECEIPT)
            previous = (migrated / ASSEMBLY).read_bytes()
            invoke(migrated)
            checks.check(f"migration-v{revision}: previous metadata unchanged", (migrated / METADATA).read_bytes() == expected_metadata)
            verify_patches(checks, migrated, previous, profile, baseline[str(args.manifest)], hashlib.sha256(previous).hexdigest())
            checks.check(f"migration-v{revision}: historical resource retained inert", resource(migrated / ASSEMBLY, OLD_RECEIPT) == historical)

        malformed = run / "malformed"
        seed(malformed, args.backup, args.unity_player)
        (malformed / METADATA).write_bytes(b"bad!")
        before_failure = file_hashes(malformed)
        invoke(malformed, success=False)
        checks.check("malformed metadata failure preserves every input", file_hashes(malformed) == before_failure and resource(malformed / ASSEMBLY, RECEIPT) is None)

        if args.oracle:
            oracle = run / "oracle"
            seed(oracle, args.backup, args.unity_player)
            (oracle / BUNDLE).write_bytes(stale_bundle)
            result_path = run / "oracle-result.json"
            command = [str(args.oracle), "patch", "--game-dir", str(oracle), "--patch-info", str(args.manifest),
                       "--patch-only", "--metadata-mode", "preserve", "--bundle-version-mode", "preserve", "--result", str(result_path)]
            result = subprocess.run(command, cwd=oracle, capture_output=True, text=True, timeout=180,
                                    creationflags=subprocess.CREATE_NO_WINDOW)
            (run / "oracle-stdout.txt").write_text(result.stdout, encoding="utf-8")
            (run / "oracle-stderr.txt").write_text(result.stderr, encoding="utf-8")
            checks.check("original CLI completed", result.returncode == 0, {"exitCode": result.returncode, "stderr": result.stderr[-2000:]})
            oracle_receipt = json.loads(resource(oracle / ASSEMBLY, RECEIPT))
            checks.check("native receipt matches original CLI writes", oracle_receipt["patches"] == full_receipt["patches"])
            own_bytes, oracle_bytes = (game / ASSEMBLY).read_bytes(), (oracle / ASSEMBLY).read_bytes()
            _, sections = pe_sections(original)
            checks.check("native executable bytes match original CLI", all(own_bytes[start:start + size] == oracle_bytes[start:start + size]
                         for _, start, size, flags in sections if flags & 0x20000000))
            checks.check("native metadata and bundle match original CLI", all(digest(game / name) == digest(oracle / name) for name in (METADATA, BUNDLE)))
        return 0
    except Exception as error:
        if not checks.failed:
            checks.failed += 1
        print(f"FAIL: {type(error).__name__}: {error}", file=sys.stderr)
        (run / "failure.txt").write_text(f"{type(error).__name__}: {error}\n", encoding="utf-8")
        return 1
    finally:
        unchanged = all(path.is_file() and digest(path) == value for text, value in baseline.items() for path in [Path(text)])
        try:
            checks.check("all original fixtures and supplied artifacts unchanged", unchanged)
        finally:
            summary = {"passed": checks.passed, "failed": checks.failed, "gameExecuted": False,
                       "artifacts": str(run), "originalsUnchanged": unchanged}
            (run / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
            print(json.dumps(summary), flush=True)
            checks.log.close()


if __name__ == "__main__":
    raise SystemExit(main())
