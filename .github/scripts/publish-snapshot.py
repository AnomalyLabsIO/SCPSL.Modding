"""Update the rolling prerelease with the two ZIPs tested on Windows."""
import hashlib
import json
import os
from datetime import datetime, timezone
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from zipfile import ZipFile

TAG = "snapshot-latest"
REPO = os.environ["GITHUB_REPOSITORY"]
SHA = os.environ["GITHUB_SHA"]
API = f"https://api.github.com/repos/{REPO}"


def api(method, path, data=None):
    binary = isinstance(data, bytes)
    headers = {"Authorization": "Bearer " + os.environ["GH_TOKEN"],
               "Content-Type": "application/octet-stream" if binary else "application/json"}
    if data is not None and not binary:
        data = json.dumps(data).encode()
    request = Request(path if binary else f"{API}/{path}", data, headers, method=method)
    with urlopen(request, timeout=120) as response:
        return json.loads(response.read() or b"null")


def lookup(path):
    try:
        return api("GET", path)
    except HTTPError as error:
        if error.code != 404:
            raise
        return None


def snapshot():
    date = datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")
    notes = [f"Built from [main at {SHA[:8]}](https://github.com/{REPO}/commit/{SHA}) on {date}.",
             "Both packages require a game prepared by ModPatch."]
    loader = os.environ.get("LOADER_COMMIT")
    if loader:
        notes.append(f"Full includes [MelonLoader Standalone at {loader[:8]}]"
                     f"(https://github.com/AnomalyLabsIO/MelonLoader/commit/{loader}).")
    files = {}
    for variant in ("Full", "Minimal"):
        path = Path(f"build/SCPSL.Modding.{variant}.win-x64.zip")
        data = path.read_bytes()
        digest = hashlib.sha256(data).hexdigest()
        if digest != os.environ[f"{variant.upper()}_SHA256"]:
            raise ValueError(f"{variant} artifact checksum mismatch")
        with ZipFile(path) as archive:
            if archive.comment.decode() != SHA or archive.testzip() is not None:
                raise ValueError(f"Corrupt {variant} ZIP or unexpected source commit")

        # ModLaunch consumes Full at the original download URL and checks the sidecar name.
        name = "SCPSL.Modding.win-x64.zip" if variant == "Full" else path.name
        files[name] = (data, f"{variant} ({name})")
        files[name + ".sha256"] = (f"{digest.upper()}  {name}\n".encode(), f"{variant} ({name}.sha256)")
        notes.append(f"**{variant}** SHA-256 `{digest}`")
    return files, "\n\n".join(notes)


def current():
    if api("GET", "git/ref/heads/main")["object"]["sha"] != SHA:
        print("Skipping superseded main commit", SHA)
        return False
    return True


def publish():
    files, notes = snapshot()
    if not current():
        return

    tag = lookup(f"git/ref/tags/{TAG}")
    release = lookup(f"releases/tags/{TAG}")
    if not release:
        release = api("POST", "releases", {
            "tag_name": TAG, "target_commitish": SHA, "draft": True, "prerelease": True,
            "name": "SCPSL.Modding Snapshot (win-x64)",
        })
    if not release["prerelease"] or release.get("immutable"):
        raise RuntimeError(f"{TAG} must be a mutable prerelease")

    assets = {asset["name"]: f"releases/assets/{asset['id']}" for asset in release["assets"]}
    upload = release["upload_url"].split("{")[0]
    url = f"releases/{release['id']}"
    ref = f"git/refs/tags/{TAG}"
    old_sha = None
    staged = {}
    backups = {}
    published = False
    try:
        # Stage and verify every asset before changing any live filename.
        for name, (data, _) in files.items():
            pending = "pending-" + name
            if pending in assets:
                api("DELETE", assets[pending])
            asset = api("POST", f"{upload}?name={pending}", data)
            staged[name] = f"releases/assets/{asset['id']}"
            if asset["digest"] != "sha256:" + hashlib.sha256(data).hexdigest():
                raise ValueError(f"Upload digest mismatch for {name}")

        if not current():
            return

        for name, (_, label) in files.items():
            backup = "previous-" + name
            if name in assets and backup in assets:
                api("DELETE", assets[backup])
            if name in assets:
                api("PATCH", assets[name], {"name": backup})
                backups[name] = assets[name]
            api("PATCH", staged[name], {"name": name, "label": label})

        # target_commitish only creates a missing tag. Move the existing ref explicitly.
        if tag and tag["object"]["sha"] != SHA:
            api("PATCH", ref, {"sha": SHA, "force": True})
            old_sha = tag["object"]["sha"]
        api("PATCH", url, {"draft": False, "prerelease": True, "make_latest": "false",
                           "target_commitish": SHA, "body": notes})
        published = True
    finally:
        # A dropped response can hide a successful first publication.
        if not published and (not release["draft"] or api("GET", url)["draft"]):
            if release["draft"]:
                api("DELETE", url)
            else:
                for name, asset_url in staged.items():
                    api("DELETE", asset_url)
                    if name in backups:
                        api("PATCH", backups[name], {"name": name})
            if old_sha:
                api("PATCH", ref, {"sha": old_sha, "force": True})

    for name, asset_url in backups.items():
        try:
            api("DELETE", asset_url)
        except URLError as error:
            print(f"::warning::Could not clean up previous-{name} ({error})")
    print(f"Published {TAG} for {SHA}")


if __name__ == "__main__":
    publish()
