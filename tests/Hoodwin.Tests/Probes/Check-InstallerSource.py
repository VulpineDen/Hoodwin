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
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[3]
    bundle = args.bundle.resolve()
    record = json.loads((bundle / "1.0.0" / "build.json").read_text(encoding="utf-8-sig"))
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

    with ZipFile(bundle / "product-source.zip") as archive:
        names = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
        if len(names) != len(expected) or set(names) != set(expected):
            raise RuntimeError("Product export inventory differs from the recorded revision")
        for name in names:
            data = archive.read(name)
            object_id = hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest()
            if object_id != expected[name]:
                # git archive applies the project's Windows line-ending attributes.
                exported = subprocess.check_output(git + ["cat-file", "--filters", f"--path={name}", expected[name]])
                if data != exported:
                    raise RuntimeError(f"Git blob differs: {name}")
            inspect(name, data)
    inputs = {item["path"].replace("\\", "/"): item["sha256"].lower() for item in record["packagingInputs"]}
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
            inspect(name, data)
    result = {"productCommit": commit, "verifiedGitBlobs": len(expected), "verifiedInstallerInputs": len(inputs),
              "privatePathKeyOrBuildResidueMatches": sorted(set(findings))}
    (bundle / "source-check.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result))
    return bool(findings)


if __name__ == "__main__":
    raise SystemExit(main())
