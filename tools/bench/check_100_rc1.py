"""Rebuild RC1 from its archive and exercise packaging failure paths in isolation."""
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import json
import shutil
import subprocess
import sys

root = Path(__file__).resolve().parents[2]
archive = root / "release/1.15.41/RuntimeAccelerator-1.0.0-rc1.zip"
prefix = "Runtime Accelerator 1.0.0-rc1/"
with TemporaryDirectory() as tmp:
    base = Path(tmp)
    mod = base / "ReboundGuard"
    tool = base / "release/dev_package.py"
    tool.parent.mkdir()
    shutil.copyfile(root / "release/dev_package.py", tool)
    with ZipFile(archive) as z:
        names = z.namelist()
        if len(names) != len(set(n.casefold() for n in names)):
            raise ValueError("Duplicate file")
        for name in names:
            key = name.removeprefix(prefix)
            if key == name or set(key.split("/")) & {"", ".", ".."} or "\\" in key or ":" in key:
                raise ValueError(name)
            target = mod / key
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(z.read(name))
    manifest = mod / "PUBLIC-PACKAGE.json"
    meta = json.loads(manifest.read_bytes())
    if meta["build"] != "v11541-rc-1000-1" or len(meta["files"]) + 1 != len(names):
        raise ValueError("RC1 payload mismatch")
    for item in meta["files"]:
        path = mod / item["path"]
        if not path.resolve().is_relative_to(mod) or sha256(path.read_bytes()).hexdigest().upper() != item["sha256"]:
            raise ValueError(item["path"])

    def run(error=None):
        result = subprocess.run([sys.executable, "-I", "-B", tool, base], capture_output=True, text=True)
        if error is None:
            result.check_returncode()
            if archive.read_bytes() != (base / archive.name).read_bytes():
                raise ValueError("Rebuild differs")
        elif not result.returncode or error not in result.stderr:
            raise ValueError(f"Expected rejection for {error}")

    run()
    xml = mod / "filelist.xml"
    data = xml.read_bytes()
    original = manifest.read_bytes()
    for before, after, reason in [
        (b"3848036735", b"3848036736", "Wrong Workshop target"),
        (b"2559634234", b"0", "LuaCs dependency"),
        (b'isoptional="False"', b'isoptional="True"', "LuaCs dependency"),
        (b'order="Below"', b'order="Above"', "LuaCs dependency"),
        (b'expectedhash="C', b'expectedhash="D', "expectedhash"),
    ]:
        manifest.write_bytes(original.replace(before, after))
        xml.write_bytes(data.replace(before, after))
        run(reason)
    xml.write_bytes(data)
    manifest.write_bytes(original)
    with (mod / "CSharp/Server/PositionWheel.cs").open("ab") as f:
        f.write(b"// unexpected change")
    run("Manifest stale")
    print(f"RC1 verified {len(names)} files, identical rebuild and 6 rejected mutations")
