"""Build a local LuaCs development package. No game files or publishing steps."""
from hashlib import md5, sha256
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
from xml.etree import ElementTree
import argparse
import json
import re

source = Path(__file__).resolve().parents[1] / "ReboundGuard"
manifest = "PUBLIC-PACKAGE.json"
extras = {"Collect-Reports.ps1", "Optional/Install-KnownModFixes.ps1", "Optional/README.zh-CN.md",
          "Optional/compat/TSM-accessoriesbuff.lua", "README.zh-CN.md", "filelist.xml", "preview.jpg"}


def payload():
    files = {}
    for path in sorted(source.rglob("*"), key=lambda p: p.as_posix().lower()):
        key = path.relative_to(source).as_posix()
        if path.is_symlink():
            raise ValueError("Symlink in mod directory: " + key)
        if path.is_dir() or key == manifest:
            continue
        if key not in extras and not re.fullmatch(r"CSharp/(Shared|Server|Client)/[\w.-]+\.cs", key):
            raise ValueError("Unexpected file in mod directory: " + key)
        data = path.read_bytes()
        files[key] = data if key == "preview.jpg" else data.replace(b"\r\n", b"\n")
    if extras.difference(files):
        raise ValueError("Missing files: " + str(extras.difference(files)))
    return files


def build(out, refresh):
    files = payload()
    meta = json.loads((source / manifest).read_text(encoding="utf-8-sig"))
    xml = ElementTree.fromstring(files["filelist.xml"])
    plugin = files["CSharp/Shared/Plugin.cs"].decode("utf-8-sig")
    version = re.search(r'ModVersion = "([^"]+)"', plugin)[1]
    label = re.search(r'BuildLabel = "([^"]+)"', plugin)[1]
    if (version, label, version, meta["file_id"]) != (meta["mod_version"], meta["build"],
                                                       xml.get("modversion"), xml.get("steamworkshopid")):
        raise ValueError("Plugin, filelist and package metadata disagree")
    if xml.get("steamworkshopid") != "3848036735" or meta["app_id"] != 602960:
        raise ValueError("Wrong Workshop target")
    deps = xml.findall("Dependency")
    required = {"identifier": "luacs", "ids": "2559634234", "isoptional": "False", "order": "Below"}
    if len(deps) != 1 or any(deps[0].get(k) != v for k, v in required.items()):
        raise ValueError("Expected a single required LuaCs dependency below RA")
    # This LuaCs package declares dependencies only. In 1.15.40.0 there are
    # no registered ContentFile hashes before the UTF-8 name and ModVersion.
    if any(entry.tag != "Dependency" for entry in xml):
        raise ValueError("Content files require the game content hash calculation")
    expected = md5((xml.attrib["name"] + version).encode("utf-8"), usedforsecurity=False).hexdigest().upper()
    if xml.get("expectedhash") != expected:
        raise ValueError("Wrong Barotrauma expectedhash, calculated " + expected)
    print("Barotrauma expectedhash", expected)
    revision = re.fullmatch(r"v\d+-(dev|rc)-\d+-(\d+)", label)
    if not revision:
        raise ValueError("Expected a development build or release candidate")
    meta["files"] = [{"path": k, "sha256": sha256(v).hexdigest().upper()} for k, v in files.items()]
    data = (json.dumps(meta, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if refresh:
        (source / manifest).write_bytes(data)
    elif (source / manifest).read_bytes().replace(b"\r\n", b"\n") != data:
        raise ValueError("Manifest stale. Inspect changes before using --refresh")
    files[manifest] = data
    tag = version + "-" + revision[1] + revision[2]
    root = "Runtime Accelerator " + tag + "/"
    out.mkdir(exist_ok=True, parents=True)
    archive = out / ("RuntimeAccelerator-" + tag + ".zip")
    with ZipFile(archive, "w") as z:
        for key, data in files.items():
            info = ZipInfo(root + key, date_time=(2026, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            z.writestr(info, data, compress_type=ZIP_DEFLATED, compresslevel=9)
    with ZipFile(archive) as z:
        if z.namelist() != [root + k for k in files] or any(z.read(root + k) != v for k, v in files.items()):
            raise ValueError("Archive validation failed")
    print(archive.name, len(files), "files", sha256(archive.read_bytes()).hexdigest())


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("directory", type=Path)
    args.add_argument("--refresh", action="store_true", help="Update tracked manifest after source edits")
    options = args.parse_args()
    build(options.directory, options.refresh)
