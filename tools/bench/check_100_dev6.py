"""Recheck the dev6 ZIP and anonymous loopback evidence with Python 3.11+."""
from hashlib import md5, sha256
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile
import json
import re

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "docs/bench-data/ra-100-dev6"
BUNDLE = ROOT / "release/RuntimeAccelerator-1.0.0-dev6.zip"
LABEL = "v11540-dev-1000-6"
PCT = r"(?:0|[1-9][0-9]?|100)%"
LINE = rf"CPU 单核 {PCT}  内存 {PCT}"


def check(ok, msg):
    if not ok:
        raise ValueError(msg)


def package():
    check(sha256(BUNDLE.read_bytes()).hexdigest() ==
          "538f5ac9a6ed4790f7b375936d668c63b837e1ba00180cf98f1b8ee2b1a67507", "dev6 archive digest")
    with ZipFile(BUNDLE) as archive:
        files = {p.split("/", 1)[1]: archive.read(p) for p in archive.namelist()}
        check(len(files) == len(archive.namelist()) and not archive.testzip(), "archive entries")
    manifest = json.loads(files["PUBLIC-PACKAGE.json"])
    check(manifest["build"] == LABEL and {r["path"]: r["sha256"] for r in manifest["files"]} ==
          {k: sha256(b).hexdigest().upper() for k, b in files.items() if k != "PUBLIC-PACKAGE.json"}, "manifest")
    xml = ElementTree.fromstring(files["filelist.xml"])
    expected = md5((xml.attrib["name"] + xml.attrib["modversion"]).encode(), usedforsecurity=False)
    check(all(c.tag == "Dependency" for c in xml) and xml.attrib["expectedhash"] == expected.hexdigest().upper(),
          "content package hash")
    root = ROOT / "ReboundGuard"
    if f'BuildLabel = "{LABEL}"' in (root / "CSharp/Shared/Plugin.cs").read_text(encoding="utf-8-sig"):
        check({f.relative_to(root).as_posix() for f in root.rglob("*") if f.is_file()} == set(files), "package tree")
        for k, data in files.items():
            local = (root / k).read_bytes()
            check(data == (local if k.endswith(".jpg") else local.replace(b"\r\n", b"\n")), k)
    digest = sha256()
    for path in sorted(files, key=str.lower):
        if path.startswith("CSharp/") and path.endswith(".cs"):
            digest.update(path.removeprefix("CSharp/").encode() + b"\0")
            digest.update(sha256(files[path]).digest())
    return digest.hexdigest()


def verify(stem, source, n, rounds):
    rows = (DATA / (stem + ".txt")).read_text(encoding="utf-8-sig").splitlines()
    check(rows[0] == f"source={source}" and rows[1] == f"build={LABEL}", "wrong test build")
    samples, delivered, live = [], [[] for _ in range(n)], 0
    for row in rows[2:]:
        if m := re.fullmatch(rf"\S+ round load sample ({LINE}) recipients={n}", row):
            samples.append(m[1])
        elif m := re.fullmatch(rf"\[round-load\] slot=(\d+) id=(\d+) text=({LINE})", row):
            delivered[int(m[1])].append((int(m[2]), m[3]))
        elif row.startswith("[fake] "):
            check("disconnects=0 last_error=none" in row and "badRoster=0 " in row, "connection/roster")
            live += int(f" live={n} " in row and f" ingame={n} " in row)
        else:
            raise ValueError("unrecognized row")
    check(live > 0 and len(samples) == rounds, "missing live session or wrong sample count")
    for slot, messages in enumerate(delivered):
        check(len({idx for idx, _ in messages}) == rounds and
              [line for _, line in messages] == samples, f"{stem} slot {slot}")
    print(f"{stem}: {n} connected, {len(samples)} server samples, {sum(map(len, delivered))} deliveries")


if __name__ == "__main__":
    digest = package()
    verify("Load6Final", digest, 32, 2)
    verify("Load6Off", digest, 4, 0)
    print("dev6 PASS", digest)
