"""Verify the retained source archives against Git objects and the packaging inventory."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
from zipfile import ZipFile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("--release", action="store_true", help="Require every first-party input to match the recorded commit")
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[3]
    bundle = args.bundle.resolve()
    releases = []
    for path in sorted(bundle.glob("*/build.json")):
        candidate = json.loads(path.read_text(encoding="utf-8-sig"))
        if candidate["version"] != path.parent.name:
            raise RuntimeError(f"Build version differs from its directory: {path}")
        if candidate["upgradeFixture"] is False:
            releases.append((path.parent, candidate))
    if len(releases) != 1:
        raise RuntimeError(f"Expected one product build alongside optional upgrade fixtures, found {len(releases)}")
    release_dir, record = releases[0]
    commit = record["productCommit"]
    git = ["git", "-C", str(repo)]
    tree = subprocess.check_output(git + ["ls-tree", "-r", "-z", commit])
    expected = {}
    for row in tree.split(b"\0"):
        if row:
            meta, name = row.split(b"\t", 1)
            expected[name.decode()] = meta.split()[2].decode()
    forbidden = {"artifacts", "build", ".cache", "bin", "obj", ".git", "private", "browser-profile"}
    personal = re.compile(rb"[A-Z]:[\\/]+Users[\\/]+[\w.-]+[\\/]|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{25,}", re.I)
    findings = []

    def inspect(name, data):
        path = PurePosixPath(name)
        if (path.is_absolute() or ".." in path.parts or forbidden.intersection(path.parts)
                or name.startswith("docs/versions/") or path.suffix.lower() in {".pfx", ".p12", ".pdb", ".obj"}):
            findings.append(name)
        if personal.search(data) or personal.search(data.replace(b"\0", b"")):
            findings.append(name)

    def matches_git(name, data):
        blob = hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest()
        if blob == expected[name]:
            return True
        # Reproduce Windows checkout conversion using this commit's .gitattributes.
        return data == subprocess.check_output(git + [f"--attr-source={commit}", "cat-file",
                                                       "--filters", f"--path={name}", expected[name]])

    with ZipFile(bundle / "product-source.zip") as archive:
        names = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
        if len(names) != len(expected) or set(names) != set(expected):
            raise RuntimeError("Product export inventory differs from the recorded revision")
        for name in names:
            data = archive.read(name)
            if not matches_git(name, data):
                raise RuntimeError(f"Git blob differs: {name}")
            inspect(name, data)
    inputs = {item["path"].replace("\\", "/"): item["sha256"].lower() for item in record["packagingInputs"]}
    if len(inputs) != len(record["packagingInputs"]):
        raise RuntimeError("The build record lists an installer input more than once")
    if args.release:
        packaging = {name for name in expected if PurePosixPath(name).parent == PurePosixPath("packaging/windows")}
        packaging.add("scripts/build-installer.ps1")
        # Runtime prerequisite checks also use build-capture to obtain the VC runtime minimum.
        # Earlier installers used that script only from the verified product-source archive.
        if "packaging/windows/DesktopRuntimeCheck.cs" in packaging:
            packaging.add("scripts/build-capture.ps1")
        patch = bundle / "product-changes.patch"
        if record.get("productPatchSha256") or (patch.is_file() and patch.stat().st_size) or set(inputs) != packaging:
            raise RuntimeError("Release inputs differ from the selected Git tree")
    if record.get("productPatchSha256"):
        patch = (bundle / "product-changes.patch").read_bytes()
        if hashlib.sha256(patch).hexdigest() != record["productPatchSha256"].lower():
            raise RuntimeError("Product patch differs from the build record")
        inspect("product-changes.patch", patch)
    with ZipFile(bundle / "installer-source.zip") as archive:
        if len(archive.infolist()) != len(inputs) or set(archive.namelist()) != set(inputs):
            raise RuntimeError("Installer source inventory differs")
        for name, digest in inputs.items():
            data = archive.read(name)
            if hashlib.sha256(data).hexdigest() != digest:
                raise RuntimeError(f"Installer input differs: {name}")
            if args.release and not matches_git(name, data):
                raise RuntimeError(f"Installer input differs from revision {commit}: {name}")
            inspect(name, data)
        if args.release:
            archive_name = record["runtimeArchive"]["name"]
            if Path(archive_name).name != archive_name:
                raise RuntimeError("The runtime archive must be in the product build directory")
            with ZipFile(release_dir / archive_name) as runtime:
                instructions = "WINDOWS-SETUP.txt"
                source = "packaging/windows/" + instructions
                count = runtime.namelist().count(instructions)
                if count != int(source in expected) or (count and runtime.read(instructions) != archive.read(source)):
                    raise RuntimeError("The runtime ZIP contains different setup instructions")
    result = {"productCommit": commit, "verifiedGitBlobs": len(expected), "verifiedInstallerInputs": len(inputs),
              "privatePathKeyOrBuildResidueMatches": sorted(set(findings))}
    (bundle / "source-check.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result))
    return bool(findings)


if __name__ == "__main__":
    raise SystemExit(main())
