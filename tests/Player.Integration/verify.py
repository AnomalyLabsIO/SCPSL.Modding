"""Run the packaged player with an isolated Unity stub and synthetic PE receipts."""
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
from zipfile import ZipFile

from run_player import api, kernel, run

BUILD = Path(__file__).resolve().parents[2] / "build"
STUB = BUILD / "obj/x64/Release/UnityPlayerStub/bin/UnityPlayer.dll"
BOOTSTRAP = "MelonLoader/net6/MelonLoader.Bootstrap.dll"
BEGIN = api(kernel, "BeginUpdateResourceW", c.c_void_p, c.c_wchar_p, c.c_int)
UPDATE = api(kernel, "UpdateResourceW", c.c_int, c.c_void_p, c.c_void_p,
             c.c_wchar_p, c.c_ushort, c.c_void_p, c.c_uint32)
END = api(kernel, "EndUpdateResourceW", c.c_int, c.c_void_p, c.c_int)


def stamp(path, payload, name="SCPSL_MODPATCH", language=0):
    shutil.copyfile(STUB, path)
    handle = BEGIN(str(path), 0)
    if not handle:
        raise c.WinError(c.get_last_error())
    if not UPDATE(handle, 10, name, language, payload, len(payload)):
        error = c.get_last_error()
        END(handle, 1)
        raise c.WinError(error)
    if not END(handle, 0):
        raise c.WinError(c.get_last_error())


def receipt(**fields):
    record = dict(schemaVersion=1, gameVersion="15.0.0", metadataVersion=39, unityVersion="6000.4.11f1",
                  baseDllSha256="a" * 64, patchInfoSha256="b" * 64, modPatchVersion="3.1.0",
                  profile="Fixture", gameBuildType="Release",
                  patches=[dict(method="Fixture", writes=[dict(patchMethodIndex=0, fileOffset=0,
                                                              beforeHex="00", afterHex="4d")])])
    return json.dumps(record | fields, ensure_ascii=False).encode()


def snapshot(game):
    return {path.relative_to(game): (path.stat().st_mtime_ns, hashlib.sha256(path.read_bytes()).digest())
            for path in game.rglob("*") if path.is_file()}


def verify(full, minimal, game):
    player = game / "SCPSL.exe"
    assembly = game / "GameAssembly.dll"
    bootstrap = game / BOOTSTRAP
    minimal.extractall(game)
    shutil.copyfile(STUB, game / "UnityPlayer.dll")
    # No valid metadata, patch definitions or preparation libraries are needed.
    data = game / "SCPSL_Data"
    metadata = data / "il2cpp_data/Metadata/global-metadata.dat"
    metadata.parent.mkdir(parents=True)
    metadata.write_bytes(b"preserve metadata")
    (data / "globalgamemanagers").write_bytes(b"preserve bundle")
    (game / "SCPSL.FastResources.json").write_bytes(b"owned by FastResources")

    def check(label, expected_popup="SCPSL-ModLaunch", trace="", args=()):
        before = snapshot(game)
        result = run(player, 12, args, dict(SCPSL_GAME_VERSION="stale", SCPSL_METADATA_VERSION="0",
                                            SCPSL_PRELOAD_WIND="1"))
        assert snapshot(game) == before, label
        assert not result["timedOut"] and result["stdout"].strip() == trace, (label, result)
        if expected_popup:
            assert result["exitCode"] == 1 and len(result["dialogs"]) == 1, (label, result)
            assert expected_popup in str(result["dialogs"][0]["text"]), (label, result)
        else:
            assert result["exitCode"] == 73 and not result["dialogs"], (label, result)
        print("PASS", label, flush=True)

    shutil.copyfile(STUB, assembly)
    check("Minimal still requires a prepared game")
    stamp(assembly, receipt())
    check("Minimal reaches Unity without MelonLoader", None)
    assert not (game / "MelonLoader").exists()
    assembly.unlink()
    bootstrap.parent.mkdir(parents=True)
    shutil.copyfile(STUB, bootstrap)
    check("missing assembly")
    assembly.write_bytes(b"invalid PE")
    check("unreadable assembly")
    shutil.copyfile(STUB, assembly)
    check("unstamped assembly", args=["--no-mods"])
    stamp(assembly, receipt(), "OTHER")
    check("unrelated resource")
    stamp(assembly, receipt(), language=1033)
    check("non-neutral resource")
    for label, payload in [
        ("malformed JSON", b"{"),
        ("trailing garbage", receipt() + b"invalid"),
        ("malformed UTF-8", receipt().replace(b"Release", b"\xff")),
        ("wrong schema", receipt(schemaVersion=2)),
        ("invalid game version", receipt(gameVersion="15.0.256")),
        ("missing version", receipt(gameVersion=None)),
        ("invalid metadata", receipt(metadataVersion=0)),
        ("fractional metadata", receipt(metadataVersion=39.5)),
        ("no patches", receipt(patches=[])),
        ("empty writes", receipt(patches=[dict(method="Fixture", writes=[])])),
        ("version edit only", receipt(patches=[dict(method="Version", writes=[dict(
            source="gameVersionEdit", fileOffset=0, beforeHex="00", afterHex="4d")])])),
        ("build override only", receipt(patches=[dict(method="Version", writes=[dict(
            source="buildTypeOverride", fileOffset=0, beforeHex="00", afterHex="4d")])])),
        ("bad index", receipt(patches=[dict(method="Fixture", writes=[dict(patchMethodIndex=-1)])])),
    ]:
        stamp(assembly, payload)
        check(label)

    stamp(assembly, receipt(gameVersion="14.2.9", metadataVersion=31, unityVersion="6000.0.43f1"))
    check("14.2.9 versions reach bootstrap before Unity", None, "bootstrap 14.2.9 31 1")
    stamp(assembly, receipt(profile="15.0.0 – fixture", parserMetadataSha256="c" * 64,
                            patches=[dict(method="Fixture", writes=[dict(patchMethodIndex=0),
                                dict(source="buildTypeOverride", fileOffset=0, beforeHex="00", afterHex="4d")])]))
    trace = "bootstrap 15.0.0 39 1"
    check("15.0.0 versions and wind flag", None, trace)
    check("repeat launch leaves all files untouched", None, trace)
    check("disabled bootstrap reaches Unity", None, trace, ["--no-mods"])
    check("failed bootstrap blocks Unity", "MelonLoader_Initialize returned -1", trace, ["--stub-failure"])
    bootstrap.unlink()
    check("incomplete loader", "MelonLoader.Bootstrap.dll")
    full.extractall(game)
    check("packaged MelonLoader accepts --no-mods", None, args=["--no-mods"])
    before = snapshot(game)
    result = run(player, 15, ["--melonloader.hideconsole", "--melonloader.debug"],
                 {"MELONLOADER_LOADED": ""})
    assert not result["timedOut"] and result["exitCode"] == 73 and not result["dialogs"], result
    assert "Symbol Redirect Attached!" in (game / "MelonLoader/Latest.log").read_text(encoding="utf-8")
    after = snapshot(game)
    assert all(after[path] == value for path, value in before.items())
    print("PASS packaged MelonLoader initializes before Unity with original inputs intact")


def checked_package(name):
    path = BUILD / name
    checksum = path.with_suffix(".zip.sha256").read_text(encoding="ascii").strip()
    assert checksum == f"{hashlib.sha256(path.read_bytes()).hexdigest().upper()}  {path.name}"
    return ZipFile(path)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run without -O so assertions are enabled.")
    with checked_package("SCPSL.Modding.win-x64.zip") as full, \
            checked_package("SCPSL.Modding.Minimal.win-x64.zip") as minimal:
        for package in (full, minimal):
            assert package.testzip() is None
            assert len(package.namelist()) == len(set(package.namelist()))
            if os.environ.get("GITHUB_ACTIONS") == "true":
                assert package.comment.decode() == os.environ["GITHUB_SHA"]
        executables = {"SCPSL.exe", "SCPSL.FastResources.exe"}
        assert set(minimal.namelist()) == executables
        assert {name for name in full.namelist() if not name.startswith("MelonLoader/")} == executables
        assert BOOTSTRAP in full.namelist()
        for name in executables:
            assert minimal.read(name) == full.read(name)
        print("PASS Full and Minimal checksums, contents and matching executables")
        with tempfile.TemporaryDirectory(prefix="Player – ", dir=BUILD) as temp:
            verify(full, minimal, Path(temp))
