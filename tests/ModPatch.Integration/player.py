"""Qualify the final custom player with real copied inputs and a stub Unity entry.

The shipped GameAssembly and Unity engine are never executed. The existing
qualification helper runs the player hidden in a private Windows job, captures
its dialogs, and blocks HTTP proxy traffic. Evidence and copies are retained.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import sys
import uuid

from run_player import run as run_player
from verify import (ROOT, ASSEMBLY, METADATA, BUNDLE, FILES, RECEIPT, Checks,
                    digest, file_hashes, manifest, resource, seed, verify_patches)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player", required=True, type=Path)
    parser.add_argument("--patch-dll", required=True, type=Path)
    parser.add_argument("--core-dll", required=True, type=Path)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--backup", required=True, type=Path)
    parser.add_argument("--unity-stub", type=Path,
                        default=ROOT / "build/obj/x64/Release/UnityPlayerStub/bin/UnityPlayer.dll")
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Player qualification requires Windows")
    for name, value in vars(args).items():
        setattr(args, name, value.resolve(strict=True))
    helper = Path(__file__).with_name("run_player.py")
    output = ROOT / "build" / "ModPatch Integration" / ("player-" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ") + "-" + uuid.uuid4().hex[:8])
    output.mkdir(parents=True)
    checks = Checks(output)
    sources = [args.player, args.patch_dll, args.core_dll, args.manifest, args.unity_stub, helper,
               *(args.backup / name for name in FILES if name != "UnityPlayer.dll")]
    originals = {str(path): digest(path) for path in sources}
    (output / "inputs.json").write_text(json.dumps(originals, indent=2), encoding="utf-8")
    try:
        for key in (201, 202, "SCPSL_MODPATCH_LICENSE"):
            checks.check(f"player has no modding resource {key}", resource(args.player, key) is None)
        libraries = (args.core_dll, args.patch_dll)
        profiles = [profile for profile in manifest(args.manifest)["versionRanges"] if profile.get("version") == "15.0.0"]
        checks.check("fixture has one 15.0 profile", len(profiles) == 1)

        def fixture(name):
            game = output / name
            seed(game, args.backup, args.unity_stub)
            shutil.copyfile(args.player, game / "SCPSL.exe")
            for library in libraries:
                shutil.copyfile(library, game / library.name)
            return game

        def launch(game, label, success=True):
            result = run_player(game / "SCPSL.exe", 120, [])
            (output / (label + "-launch.json")).write_text(json.dumps(result, indent=2), encoding="utf-8")
            reached = result["exitCode"] == 73 and not result["dialogs"] and not result["timedOut"]
            checks.check(label + (": reached Unity stub" if success else ": aborted before Unity stub"),
                         reached if success else (result["exitCode"] not in (0, 73, None)
                                                  and not result["timedOut"] and bool(result["dialogs"])), result)
            return result

        game = fixture("first")
        checks.check("fixture contains no external patch tools or manifest",
                     not (game / "SCPSL ModPatch.exe").exists() and not (game / "patchinfo.json").exists())
        original = (game / ASSEMBLY).read_bytes()
        metadata_original = (game / METADATA).read_bytes()
        bundle_original = (game / BUNDLE).read_bytes()
        version_field = struct.pack("<I", 6) + b"15.0.0"
        checks.check("fixture has one serialized bundle version", bundle_original.count(version_field) == 1)
        stale_bundle = bundle_original.replace(version_field, struct.pack("<I", 6) + b"14.2.9")
        (game / BUNDLE).write_bytes(stale_bundle)
        launch(game, "first")
        verify_patches(checks, game, original, profiles[0], originals[str(args.manifest)], hashlib.sha256(original).hexdigest())
        checks.check("player preserved metadata and stale bundle version", (game / METADATA).read_bytes() == metadata_original
                     and (game / BUNDLE).read_bytes() == stale_bundle)
        checks.check("custom player and Unity stub unchanged", digest(game / "SCPSL.exe") == originals[str(args.player)]
                     and digest(game / "UnityPlayer.dll") == originals[str(args.unity_stub)])
        before = file_hashes(game)
        times = {name: (game / name).stat().st_mtime_ns for name in FILES}
        launch(game, "warm")
        checks.check("warm launch preserved game hashes and write times", file_hashes(game) == before
                     and times == {name: (game / name).stat().st_mtime_ns for name in FILES})
        checks.check("no extraction directory created", not (game / "modding").exists())
        for library in libraries:
            checks.check("preserved " + library.name, digest(game / library.name) == originals[str(library)])

        # The old extraction directory must never satisfy a missing sibling DLL.
        (game / "modding").mkdir()
        for library in libraries:
            sibling = game / library.name
            cached = game / "modding" / library.name
            sibling.rename(cached)
            result = launch(game, "missing-" + library.stem, success=False)
            checks.check("reported missing " + library.name, library.name in str(result["dialogs"])
                         and not sibling.exists() and digest(cached) == originals[str(library)])
            cached.rename(sibling)
        (game / "MelonLoader").mkdir()
        result = launch(game, "incomplete-loader", success=False)
        checks.check("reported missing bootstrap", "MelonLoader.Bootstrap.dll" in str(result["dialogs"]))

        malformed = fixture("malformed")
        (malformed / METADATA).write_bytes(b"bad!")
        before = file_hashes(malformed)
        launch(malformed, "malformed", success=False)
        checks.check("failed launch preserved all inputs and wrote no completion receipt",
                     file_hashes(malformed) == before and resource(malformed / ASSEMBLY, RECEIPT) is None)
        return 0
    except Exception as error:
        if not checks.failed:
            checks.failed += 1
        print(f"FAIL: {type(error).__name__}: {error}", file=sys.stderr)
        (output / "failure.txt").write_text(f"{type(error).__name__}: {error}\n", encoding="utf-8")
        return 1
    finally:
        unchanged = all(Path(path).is_file() and digest(Path(path)) == value for path, value in originals.items())
        try:
            checks.check("original fixtures and supplied artifacts unchanged", unchanged)
        finally:
            summary = {"passed": checks.passed, "failed": checks.failed, "gameExecuted": False,
                       "launcherExecuted": True, "unityStub": True, "artifacts": str(output), "originalsUnchanged": unchanged}
            (output / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
            print(json.dumps(summary), flush=True)
            checks.log.close()


if __name__ == "__main__":
    raise SystemExit(main())
