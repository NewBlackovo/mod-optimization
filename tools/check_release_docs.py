"""Verify the main release notes, links, package and archived RA checks. Python 3.11+."""
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[1]


def text(path):
    return path.read_text(encoding="utf-8-sig")


def verify():
    manifest = json.loads(text(ROOT / "ReboundGuard/PUBLIC-PACKAGE.json"))
    build = manifest["build"]
    revision = re.fullmatch(r"v[0-9]+-(dev|rc)-[0-9]+-([0-9]+)", build)
    if not revision:
        raise ValueError("Unknown build channel")
    version = manifest["mod_version"] + "-" + revision[1] + revision[2]
    notes = ROOT / f"docs/RA-{version}.md"
    # Allow a versioned release directory but reject ambiguous duplicate ZIPs.
    archive, = (ROOT / "release").rglob(f"RuntimeAccelerator-{version}.zip")
    if f'BuildLabel = "{build}"' not in text(ROOT / "ReboundGuard/CSharp/Shared/Plugin.cs"):
        raise ValueError("Plugin build differs from the manifest")
    if sha256(archive.read_bytes()).hexdigest() not in text(notes):
        raise ValueError(f"Missing or stale archive digest in {notes.name}")
    pages = [ROOT / name for name in ("README.md", "PROJECT_STATUS.md", "HANDOFF.md")]
    for page in pages + [notes]:
        if build not in text(page) or archive.name not in text(page):
            raise ValueError(f"Check the build and download link in {page.name}")
    count = 0
    for page in pages + [notes, ROOT / "AGENTS.md", ROOT / "tools/README.md",
                         ROOT / "docs/DEVELOPMENT.md", ROOT / "docs/benchmark-archive/README.md"]:
        for link in re.findall(r"\]\(([^)\s]+)\)", text(page)):
            url = urlsplit(link)
            if url.scheme or url.netloc or not url.path:
                continue
            target = (page.parent / unquote(url.path)).resolve()
            if not target.is_relative_to(ROOT) or not target.exists():
                raise ValueError(f"{page.relative_to(ROOT)} broken local link {link}")
            count += 1
    print(f"{build} release documents OK, {count} local links", flush=True)
    for number in (*range(2, 7), 13):
        subprocess.run([sys.executable, "-I", "-B", f"tools/bench/check_100_dev{number}.py"],
                       cwd=ROOT, check=True)


if __name__ == "__main__":
    verify()
