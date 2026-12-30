"""Check original NTCS Workshop payloads before staging them into a private lab."""
import argparse
import hashlib
import json
from pathlib import Path
from xml.etree import ElementTree as ET

LOCK = Path(__file__).with_name("workshop.json")


def inventory(folder):
    package = ET.parse(folder / "filelist.xml").getroot()
    digest = hashlib.sha256()
    files = 0
    for path in sorted(folder.rglob("*")):
        name = path.relative_to(folder)
        if name.parts[0] == ".DepotDownloader":
            continue
        if path.is_symlink():
            raise ValueError("unexpected link")
        if path.is_file():
            digest.update(name.as_posix().encode() + b"\0")
            digest.update(hashlib.sha256(path.read_bytes()).digest())
            files += 1
    return dict(name=package.get("name"), version=package.get("modversion"),
                declared_id=package.get("steamworkshopid"), files=files,
                affliction_files=sum(x.tag.lower()=="afflictions" for x in package),
                sha256=digest.hexdigest())


def core_config(root, template, destination, arm):
    """Produce a new config for a disposable core-only server. Never edit the template."""
    if arm not in ("A", "R"):
        raise ValueError("invalid arm")
    lock = json.loads(LOCK.read_text(encoding="utf8"))
    package, = [p for p in lock["packages"] if p["id"] == "3744761298"]
    if package["requires"] != ["2559634234"]:
        raise ValueError("check NT core dependencies")
    found = inventory(root / package["id"])
    if any(package[k] != v for k, v in found.items()):
        raise ValueError("different NT core payload")
    tree = ET.parse(template)
    regular, = tree.findall(".//regularpackages")
    regular.clear()
    names = ["LuaCsForBarotraumaPlugin"]
    if arm == "R":
        names.append("ReboundGuard")
    names.append(package["id"])
    for name in names:
        if not (root/name/"filelist.xml").is_file():
            raise ValueError("missing package " + name)
        ET.SubElement(regular, "package", path=f"LocalMods/{name}/filelist.xml")
    with destination.open("xb") as out:
        tree.write(out, encoding="utf-8", xml_declaration=True)


def check(root):
    lock = json.loads(LOCK.read_text(encoding="utf8"))
    packages = lock["packages"]
    ids = {p["id"] for p in packages}
    if len(ids) != len(packages) or len(ids) != 16 or "3744761298" not in ids:
        raise ValueError("incomplete collection lock")
    for p in packages:
        if not p["id"].isdigit() or not set(p["requires"]) <= ids | {"2559634234"}:
            raise ValueError("unexpected dependency")
        found = inventory(root / p["id"])
        if any(p[k] != found[k] for k in found):
            raise ValueError("different payload: " + p["id"])
        if p["declared_id"] != p["id"]:
            print("ID mismatch", p["id"], p["declared_id"], p["name"])
    print("Verified payloads", len(ids), "affliction XML entries", sum(p["affliction_files"] for p in packages))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--core", choices=("A", "R"))
    parser.add_argument("--template", type=Path)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    if args.core and args.template and args.out:
        core_config(args.root, args.template, args.out, args.core)
    elif args.core or args.template or args.out:
        parser.error("specify --core, --template and --out together")
    else:
        check(args.root)
