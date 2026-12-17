"""python verify.py <SCPSL.FastResources.exe> <original game directory> [SCPSL.Modding.Patch.dll]

Only test fixtures under build are changed. The optional native export exercises
the actual pre-Unity refresh path without launching a game on synthetic assets.
"""
from pathlib import Path
import ctypes
import hashlib
import json
import shutil
import stat
import struct
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
ASSET = "SCPSL_Data/resources.assets"
MEDIA = "SCPSL_Data/resources.resource"
FACILITY = "SCPSL_Data/sharedassets2.assets"
SOUNDS = "SCPSL_Data/sharedassets2.resource"
STATE = "SCPSL.FastResources.json"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def identity(path):
    info = path.stat()
    return info.st_ino, info.st_size, info.st_mtime_ns


def audio(name, channels=2, seconds=15, preload=True, background=False, load=0, codec=1, source=MEDIA):
    b = name.encode()
    fields = struct.pack("<iiiifii4B", load, channels, 48000, 16, seconds, 0, 0, preload, background, 1, 0)
    media = Path(source).name.encode()
    stream = struct.pack("<I", len(media)) + media + bytes(-len(media) % 4) + struct.pack("<QQi", 0, 8, codec)
    return struct.pack("<I", len(b)) + b + bytes(-len(b) % 4) + fields + stream


def fixture(records, revision, padding=16):
    # Deliberately unrelated path IDs, varied class indices and a physical
    # object order opposite to the directory. Include a non-AudioClip decoy.
    classes = [21, 114, 83] if revision % 2 else [83, 21]
    meta = bytearray(f"6000.4.{revision}f1\0".encode() + struct.pack("<iBi", 19, 0, len(classes)))
    for cls in classes:
        meta += struct.pack("<iBh", cls, 0, -1) + bytes(32 if cls == 114 else 16)
    rows = records + [(21, audio("WindUpHeavy"))]
    meta += struct.pack("<i", len(rows))
    meta += bytes(-len(meta) % 4)
    data = bytearray()
    positions = []
    for _, record in reversed(rows):
        positions.insert(0, len(data))
        data += record
        data += bytes(-len(data) % 16)
    for i, ((cls, record), pos) in enumerate(zip(rows, positions)):
        meta += struct.pack("<qQII", revision * 10000 + i * 17, pos, len(record), classes.index(cls))
    meta += bytes(13)
    offset = 48 + len(meta) + (-len(meta) % 16) + padding
    header = struct.pack(">IIIIIiQQQ", 0, 0, 22, 0, 0, len(meta), offset + len(data), offset, 0)
    payload = header + meta + bytes(offset - len(header) - len(meta)) + data
    return payload, [offset + p + ((struct.unpack_from("<I", row)[0] + 7) & ~3) + 29
                     for (_, row), p in zip(rows, positions)]


def verify(exe, game, root, library):
    root.mkdir()
    (root / "SCPSL_Data").mkdir()
    for rel in (ASSET, MEDIA):
        shutil.copyfile(game / rel, root / rel)
    local = root / exe.name
    shutil.copyfile(exe, local)
    asset, media, state = root / ASSET, root / MEDIA, root / STATE
    lock = root / ".modpatch.lock"
    sentinel = asset.with_suffix(".assets.scpsl-modding.tmp")
    sentinel.write_bytes(b"keep")

    def run(command, code=0, message="", unchanged=True):
        before = identity(asset)
        args = [local] if command == "default" else [local, command, root]
        p = subprocess.run(args, cwd=root.parent, text=True, capture_output=True, timeout=60)
        output = p.stdout + p.stderr
        assert p.returncode == code and message in output, (command, p.returncode, output)
        if unchanged:
            assert identity(asset) == before
        assert list(asset.parent.glob("*.tmp")) == [sentinel] and sentinel.read_bytes() == b"keep"
        print("PASS", command, output.strip().splitlines()[-1], flush=True)

    original, media_before = digest(asset), identity(media)
    run("default", message="Automatic updates off")
    run("wrong", 2, "Usage")
    lock.write_bytes(b"in use")
    run("apply", 1)
    assert lock.read_bytes() == b"in use"
    lock.unlink()
    with asset.open("rb"):
        run("apply", 1, "Cannot replace")
    asset.chmod(stat.S_IREAD)
    try:
        run("apply", 1, "read-only")
    finally:
        asset.chmod(stat.S_IWRITE)
    assert not state.exists()
    run("apply", unchanged=False)
    record = json.loads(state.read_text())
    assert record["Original"] == original and record["Prepared"] == digest(asset)
    assert record["Enabled"] and len(record["Changed"]) == len(set(record["Changed"])) > 0
    assert set(record["Changed"]) <= {line[2:] for line in (ROOT / "SCPSL.FastResources/Clips.txt").read_text(encoding="utf-8").splitlines()}
    # Compare every byte independently. All differences must be 0 -> 1.
    changes = 0
    with (game / ASSET).open("rb") as src, asset.open("rb") as dst:
        while chunk := src.read(4096):
            updated = dst.read(4096)
            assert len(chunk) == len(updated)
            if chunk != updated:
                for a, b in zip(chunk, updated):
                    if a != b:
                        assert (a, b) == (0, 1)
                        changes += 1
        assert not dst.read(1) and changes == len(record["Changed"])
    print("PASS", changes, "individual flag changes")
    run("status", message="0 pending")
    run("apply", message="Already optimized")
    run("restore", message="Restored", unchanged=False)
    run("restore", message="No changes recorded")
    assert digest(asset) == original and not state.exists() and not lock.exists()
    assert identity(media) == media_before and digest(media) == digest(game / MEDIA)
    print("PASS original file restored and separate audio unchanged")

    media.write_bytes(b"media-01")
    first, flags = fixture([(83, audio("WindUpHeavy")), (83, audio("Ambient1", 1)),
        (83, audio("Ambient1")), (83, audio("Ambient6", seconds=4)), (83, audio("Ambient6")),
        (83, audio("Disguise End Warning", background=True)), (83, audio("FireHeavy", preload=False)),
        (83, audio("Untargeted")), (83, audio("Elevator", load=1)),
        (83, audio("Ambient7")), (83, audio("Ambient7")), (83, audio("1576_Loop_main", codec=2))], 37)
    asset.write_bytes(first)
    run("apply", message="applied 3 ", unchanged=False)
    wanted = bytearray(first)
    for index in (0, 2, 4):
        wanted[flags[index]] = 1
    assert asset.read_bytes() == wanted
    print("PASS names, duplicates, original flags, load modes, duration, class and codec")
    # Simulate a patch replacing the optimized file. Names change position,
    # one gets a new native background setting and the others disappear.
    patch, moved = fixture([(83, audio("FireHeavy")), (83, audio("WindUpHeavy", background=True)),
        (83, audio("Ambient7")), (83, audio("Renamed"))], 42, 8192)
    asset.write_bytes(patch)
    media.write_bytes(b"media-02")
    if library:
        for rel in ("UnityPlayer.dll", "GameAssembly.dll", "SCPSL_Data/il2cpp_data/Metadata/global-metadata.dat"):
            (root / rel).parent.mkdir(exist_ok=True, parents=True)
            shutil.copyfile(game / rel, root / rel)
        prepare = ctypes.CDLL(str(library)).SCPSL_Modding_PrepareGameV1
        prepare.argtypes = ctypes.c_wchar_p, ctypes.c_wchar_p, ctypes.c_uint32
        prepare.restype = ctypes.c_int

        def refresh():
            error = ctypes.create_unicode_buffer(2048)
            assert prepare(str(root), error, len(error)) == 0, error.value
            wind = ctypes.create_unicode_buffer(8)
            ctypes.windll.kernel32.GetEnvironmentVariableW("SCPSL_PRELOAD_WIND", wind, len(wind))
            return wind.value
        refresh()
        before = identity(asset), identity(state)
        refresh()
        assert (identity(asset), identity(state)) == before
        print("PASS native refresh after update and no writes on subsequent launch")
    else:
        run("apply", message="applied 2 ", unchanged=False)
    wanted = bytearray(patch)
    wanted[moved[0]] = wanted[moved[2]] = 1
    assert asset.read_bytes() == wanted
    assert set(json.loads(state.read_text())["Changed"]) == {"FireHeavy", "Ambient7"}
    run("restore", message="Restored 2", unchanged=False)
    assert asset.read_bytes() == patch and not state.exists()
    if library:
        refresh()
        assert asset.read_bytes() == patch and not state.exists()
        print("PASS restore disables automatic changes")

    # An existing opt-in is independently upgraded when a compatible facility
    # file appears. Keep the previous startup undo bytes and existing game flags.
    run("apply", unchanged=False)
    old = json.loads(state.read_text())
    assert old["Version"] == 1
    old.pop("Facility", None)
    state.write_text(json.dumps(old))
    facility, sounds = root / FACILITY, root / SOUNDS
    sounds.write_bytes(b"audio-01")

    def shared(name, **options):
        return 83, audio(name, source=SOUNDS, **options)

    initial, positions = fixture([
        shared("Int Wind", preload=False), shared("EXT Wind", preload=False),
        shared("Doctor Lab"), shared("MicroAudioLog", background=True),
        shared("LightContainment", channels=1), shared("Melancholy", preload=False),
        shared("Int Wind", preload=True), shared("00706_SFX"), shared("00706_SFX"),
        shared("Forget About Your Fears", load=2), shared("Untargeted")], 2)
    facility.write_bytes(initial)
    expected = bytearray(initial)
    for index in (0, 1, 2):
        expected[positions[index]] = 1
    run("status", message="sharedassets2.assets: 4/12")
    assert facility.read_bytes() == initial and json.loads(state.read_text()) == old
    if library:
        assert refresh() == "1"
    else:
        run("apply", message="applied 3 ")
    assert asset.read_bytes() == wanted and facility.read_bytes() == expected
    record = json.loads(state.read_text())
    assert record["Version"] == 2 and all(record[k] == old[k] for k in ("Original", "Prepared", "Changed"))
    assert set(record["Facility"]["Changed"]) == {"Int Wind", "EXT Wind", "Doctor Lab"}
    before = identity(facility), identity(state)
    run("apply", message="Already optimized")
    if library:
        refresh()
    assert (identity(facility), identity(state)) == before
    print("PASS existing receipt upgraded, duplicate names and imported flags preserved")

    # A patch can move objects in either file without invalidating the other.
    new, moved = fixture([shared("Int Wind", preload=False), shared("Melancholy"),
                          shared("Doctor Lab", background=True)], 7, 4096)
    facility.write_bytes(new)
    expected = bytearray(new)
    expected[moved[0]] = expected[moved[1]] = 1
    if library:
        assert not refresh()  # only one verified wind loop remains
    else:
        run("apply", message="applied 2 ")
    assert asset.read_bytes() == wanted and facility.read_bytes() == expected
    assert all(json.loads(state.read_text())[k] == old[k] for k in ("Original", "Prepared", "Changed"))
    asset.write_bytes(first)
    if library:
        refresh()
    else:
        run("apply", message="applied 3 ", unchanged=False)
    assert len(json.loads(state.read_text())["Changed"]) == 3 and facility.read_bytes() == expected
    assert json.loads(state.read_text())["Facility"]["Prepared"] == digest(facility)
    run("restore", unchanged=False)
    assert asset.read_bytes() == first and facility.read_bytes() == new and not state.exists()
    assert sounds.read_bytes() == b"audio-01"
    print("PASS independent replacements, full rollback and media unchanged")

    asset.write_bytes(patch)
    # A bad or locked second file must not leave a partial manual apply.
    with facility.open("rb"):
        run("apply", 1, "Cannot replace")
    assert facility.read_bytes() == new and not state.exists()
    facility.write_bytes(new[:-1])
    run("apply", 1, "Unsupported sharedassets2.assets")
    assert facility.read_bytes() == new[:-1] and not state.exists()
    facility.write_bytes(new)
    run("apply", message="applied 4 ", unchanged=False)
    valid = json.loads(state.read_text())
    for invalid in (None, dict(valid["Facility"], Changed=None),
                    dict(valid["Facility"], Changed=["Int Wind", "Int Wind"])):
        state.write_text(json.dumps(dict(valid, Facility=invalid)))
        run("restore", 1, "Invalid FastResources receipt")
        assert facility.read_bytes() == expected
    state.write_text(json.dumps(valid))
    if library:
        facility.write_bytes(new[:-1])
        asset.write_bytes(patch)
        assert not refresh()
        assert asset.read_bytes() == wanted and facility.read_bytes() == new[:-1]
        facility.write_bytes(expected)
        print("PASS damaged facility file isolated on automatic refresh")
    asset.write_bytes(patch)  # interrupted restore after the startup file
    edited = bytearray(expected)
    edited[-1] ^= 1
    facility.write_bytes(edited)
    run("restore", 1, "Assets changed")
    assert facility.read_bytes() == edited and not json.loads(state.read_text())["Enabled"]
    if library:
        assert not refresh()
        assert asset.read_bytes() == patch and facility.read_bytes() == edited
    facility.write_bytes(expected)
    run("restore", message="Restored 2")
    assert facility.read_bytes() == new and not state.exists()
    facility.unlink()
    sounds.unlink()
    print("PASS interrupted restore, external edits, disabled refresh and retry")

    # 14.2.9 moved part of the startup catalog into two shared files. Simulate
    # a v2 install whose facility file already has one tool-owned flag.
    loader = root / "SCPSL_Data/sharedassets1.assets"
    loader_media = loader.with_suffix(".resource")
    loader.write_bytes(fixture([], 3)[0])
    run("status", message="3/145 eligible")
    assert not state.exists()
    loader_media.write_bytes(b"audio-01")
    intro, starts = fixture([(83, audio("Ambient6", source=loader_media.name)),
                             (83, audio("Ambient6", seconds=4, source=loader_media.name)),
                             (83, audio("Ambient1", background=True, source=loader_media.name))], 3)
    loader.write_bytes(intro)
    split, flags = fixture([shared("Doctor Lab"), shared("Diesel"), shared("Tesla_IdleEnd", background=True)], 6)
    intermediate = bytearray(split)
    intermediate[flags[0]] = 1
    sounds.write_bytes(b"audio-01")
    original_hash = hashlib.sha256(split).hexdigest().upper()
    prepared_hash = hashlib.sha256(intermediate).hexdigest().upper()
    for interrupted in ("restore", "retry", None):
        facility.write_bytes(intermediate)
        asset.write_bytes(wanted)
        state.write_text(json.dumps(dict(old, Version=2, Facility=dict(
            Original=original_hash, Prepared=prepared_hash, Changed=["Doctor Lab"]))))
        if library:
            assert not refresh()
        else:
            run("apply", message="applied 2 ")
        upgraded = json.loads(state.read_text())
        assert upgraded["Version"] == 3 and upgraded["Loader"]["Changed"] == ["Ambient6"]
        assert set(upgraded["Facility"]["Changed"]) == {"Doctor Lab", "Diesel"}
        assert upgraded["Facility"]["Intermediate"] == prepared_hash
        assert loader.read_bytes()[starts[0]] == 1 and facility.read_bytes()[flags[1]] == 1
        run("status", message="0 pending")
        run("apply", message="Already optimized")
        if interrupted:
            facility.write_bytes(intermediate)  # receipt saved, new file not installed yet
            if interrupted == "retry":
                run("apply", message="applied 1 ")
                assert json.loads(state.read_text())["Facility"] == upgraded["Facility"]
                assert facility.read_bytes()[flags[1]] == 1
        run("restore", unchanged=False)
        assert asset.read_bytes() == patch and not state.exists()
        assert loader.read_bytes() == intro and facility.read_bytes() == split
    loader.unlink()
    loader_media.unlink()
    facility.unlink()
    sounds.unlink()
    print("PASS split catalog, v2 upgrade, interrupted swap, exact three-file undo")

    run("apply", unchanged=False)
    modified = bytearray(wanted)
    modified[-1] ^= 1
    asset.write_bytes(modified)
    run("restore", 1, "Assets changed")
    assert asset.read_bytes() == modified and not json.loads(state.read_text())["Enabled"]
    asset.write_bytes(wanted)
    run("restore", message="Restored 2", unchanged=False)
    assert asset.read_bytes() == patch
    bad = bytearray(patch)
    bad[8:12] = struct.pack(">I", 99)
    invalid = [bad, patch[:-1], fixture([(83, audio("WindUpHeavy")[:-4])], 44)[0],
               fixture([(83, audio("NonTarget"))], 46)[0]]
    for damaged in invalid:
        asset.write_bytes(damaged)
        run("apply", 1)
        assert asset.read_bytes() == damaged and not state.exists()
    asset.write_bytes(patch)
    media.write_bytes(b"x")
    run("apply", 1, "Invalid AudioClip stream")
    media.write_bytes(b"media-03")
    run("apply", unchanged=False)
    if library:
        asset.write_bytes(bad)
        refresh()
        assert asset.read_bytes() == bad
        print("PASS unsupported format left alone without blocking native preparation")
    state.write_text("{")
    run("apply", 1)
    if library:
        asset.write_bytes(patch)
        refresh()
        assert asset.read_bytes() == patch
        print("PASS malformed receipt left alone without blocking native preparation")


if __name__ == "__main__":
    if not __debug__ or len(sys.argv) not in (3, 4):
        raise SystemExit(__doc__)
    build = ROOT / "build"
    build.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="FastResources-", dir=build) as temp:
        assert Path(temp).resolve().parent == build.resolve()
        verify(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), Path(temp) / "test game",
               Path(sys.argv[3]).resolve() if len(sys.argv) > 3 else None)
