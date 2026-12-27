"""Upload protected Canvas products or a draft-only connectivity test to GitHub.

No token literals, global login changes, remote deletion, or asset replacement.
Requires Windows (DPAPI) and the existing GitHub CLI.
"""

import argparse
import ctypes
from ctypes import wintypes
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import uuid
import zipfile

REPOSITORY = "Booyong/yongmu"
CREDENTIAL = Path.home() / ".config/CanvasRelease/github-yongmu.token.dpapi"


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def load_credential(path):
    if os.name != "nt":
        raise RuntimeError("This credential requires Windows DPAPI CurrentUser")

    class Blob(ctypes.Structure):
        _fields_ = [("cbData", wintypes.DWORD), ("pbData", ctypes.POINTER(ctypes.c_ubyte))]

    raw = bytes.fromhex(path.read_text(encoding="utf-8-sig").strip())
    buffer = (ctypes.c_ubyte * len(raw)).from_buffer_copy(raw)
    source = Blob(len(raw), buffer)
    result = Blob()
    crypt = ctypes.WinDLL("crypt32", use_last_error=True)
    crypt.CryptUnprotectData.argtypes = [ctypes.POINTER(Blob), ctypes.c_void_p,
                                        ctypes.c_void_p, ctypes.c_void_p,
                                        ctypes.c_void_p, wintypes.DWORD,
                                        ctypes.POINTER(Blob)]
    crypt.CryptUnprotectData.restype = wintypes.BOOL
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.LocalFree.argtypes = [ctypes.c_void_p]
    kernel.LocalFree.restype = ctypes.c_void_p
    if not crypt.CryptUnprotectData(ctypes.byref(source), None, None, None,
                                    None, 1, ctypes.byref(result)):
        raise RuntimeError(f"DPAPI decryption failed: {ctypes.get_last_error()}")
    try:
        token = ctypes.string_at(result.pbData, result.cbData).decode("utf-16-le")
    finally:
        ctypes.memset(result.pbData, 0, result.cbData)
        kernel.LocalFree(result.pbData)
    if not token or any(c.isspace() for c in token):
        raise RuntimeError("Invalid encrypted credential content")
    return token


class GitHub:
    def __init__(self, token, events):
        self.token = token
        self.events = events
        self.env = os.environ.copy()
        self.env.update(GH_TOKEN=token, GH_HOST="github.com", GH_PROMPT_DISABLED="1")
        for key in ("GITHUB_TOKEN", "GH_DEBUG"):
            self.env.pop(key, None)

    def run(self, *args, allow_404=False):
        command = ["gh", *args]
        process = subprocess.run(command, env=self.env, capture_output=True,
                                 text=True, encoding="utf-8", errors="replace",
                                 timeout=900)
        stdout = process.stdout.replace(self.token, "[REDACTED]")
        stderr = process.stderr.replace(self.token, "[REDACTED]")
        self.events.append({"command": command, "stdout": stdout,
                            "stderr": stderr, "exit_status": process.returncode})
        if process.returncode:
            if allow_404 and "HTTP 404" in stderr:
                return None
            raise RuntimeError(f"gh command failed ({process.returncode}): {stderr.strip()}")
        return stdout

    def api(self, route, allow_404=False):
        text = self.run("api", route, allow_404=allow_404)
        return json.loads(text) if text is not None else None

    def release(self, tag):
        # GitHub's tag endpoint may return 404 for an unpublished draft.
        pages = json.loads(self.run("api", "repos/" + REPOSITORY + "/releases?per_page=100",
                                    "--paginate", "--slurp"))
        matches = [release for page in pages for release in page
                   if release["tag_name"] == tag]
        if len(matches) > 1:
            raise RuntimeError("Multiple releases have the requested tag")
        return matches[0] if matches else None


def verify_asset(gh, release, name, local, directory, force_download=False):
    assets = [a for a in release["assets"] if a["name"] == name]
    if len(assets) != 1:
        raise RuntimeError(f"Expected exactly one release asset: {name}")
    asset = assets[0]
    digest = sha256(local)
    if asset["size"] != local.stat().st_size:
        raise RuntimeError(f"Remote asset size differs: {name}")
    remote = asset.get("digest")
    if remote and remote.lower() != "sha256:" + digest:
        raise RuntimeError(f"Remote asset digest differs: {name}; not overwriting")
    method = "github-digest"
    if force_download or not remote:
        directory.mkdir(parents=True, exist_ok=True)
        received = directory / name
        if received.exists() and sha256(received) != digest:
            directory = directory / uuid.uuid4().hex[:8]
            directory.mkdir()
            received = directory / name
        if not received.exists():
            gh.run("release", "download", release["tag_name"], "--repo", REPOSITORY,
                   "--pattern", name, "--dir", str(directory))
        if sha256(received) != digest:
            raise RuntimeError(f"Downloaded asset hash differs: {name}")
        method = "download-sha256"
    return {"name": name, "bytes": asset["size"], "sha256": digest,
            "remote_digest": remote, "verification": method,
            "download_url": asset["browser_download_url"]}


def execute(args, receipt):
    out = Path(args.output_dir).resolve()
    out.mkdir(parents=True, exist_ok=True)
    receipt.update(repository=REPOSITORY, mode=args.mode, output_dir=str(out),
                   credential_file=str(Path(args.credential_file).resolve()))
    if args.mode == "test-upload":
        tag = args.tag or ("upload-test-" + dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
                           + "-" + uuid.uuid4().hex[:8])
        package = out / "github-upload-test.bin"
        if not package.exists():
            package.write_bytes(os.urandom(65536))
        notes = "Draft-only upload connectivity and SHA-256 roundtrip test; not a Canvas product release."
        title = "Upload connectivity test (draft only)"
    else:
        if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", args.version):
            raise RuntimeError("Expected a four-part Canvas version")
        if not re.fullmatch(r"[a-fA-F0-9]{40}", args.ci_sha):
            raise RuntimeError("Expected the confirmed CI commit SHA")
        assets = [(Path(args.package).resolve(), args.sha256.lower())]
        assets.extend((Path(path).resolve(), digest.lower())
                      for path, digest in (args.extra_asset or []))
        names = [path.name for path, _ in assets]
        if len(set(names)) != len(names):
            raise RuntimeError("Product asset filenames must be unique")
        for path, expected_hash in assets:
            if not path.is_file() or not 0 < path.stat().st_size < 2 * 1024**3:
                raise RuntimeError(f"Asset must be a nonempty file smaller than 2 GiB: {path.name}")
            if not re.fullmatch(r"[a-fA-F0-9]{64}", expected_hash) or sha256(path) != expected_hash:
                raise RuntimeError(f"Asset SHA-256 differs from supplied evidence: {path.name}")
            if path.suffix.lower() == ".zip":
                with zipfile.ZipFile(path) as archive:
                    if archive.testzip():
                        raise RuntimeError(f"Product ZIP CRC check failed: {path.name}")
                    if path.name in ("Canvas-Update.zip", "YongMu.zip") and "CanvasCast.dll" not in archive.namelist():
                        raise RuntimeError(f"Product ZIP lacks CanvasCast.dll: {path.name}")
        notes = Path(args.notes).read_text(encoding="utf-8-sig")
        tag = "v" + args.version
        title = "Canvas " + args.version
        receipt.update(version=args.version, source_ci_sha=args.ci_sha)
    if not re.fullmatch(r"[A-Za-z0-9._-]+", tag):
        raise RuntimeError("Unsafe release tag")
    if args.mode == "test-upload":
        assets = [(package, sha256(package))]
    receipt.update(tag=tag, packages=[{"path": str(path), "name": path.name,
                                      "bytes": path.stat().st_size, "sha256": digest}
                                     for path, digest in assets])
    sums = out / "SHA256SUMS.txt"
    expected = "".join(f"{digest}  {path.name}\n" for path, digest in assets)
    if sums.exists() and sums.read_text(encoding="utf-8") != expected:
        raise RuntimeError("Existing checksum record differs; use the original transaction")
    sums.write_text(expected, encoding="utf-8")
    token = load_credential(Path(args.credential_file))
    gh = GitHub(token, receipt["commands"])
    receipt["account"] = gh.run("api", "user", "--jq", ".login").strip()
    if receipt["account"].lower() != "booyong":
        raise RuntimeError("Credential owner is not Booyong")
    repo = gh.api("repos/" + REPOSITORY)
    if repo["full_name"] != REPOSITORY or repo["private"]:
        raise RuntimeError("Unexpected repository identity or visibility")
    release = gh.release(tag)
    if release is None:
        create = ["release", "create", tag, "--repo", REPOSITORY, "--draft",
                  "--title", title, "--notes", notes, "--target", repo["default_branch"]]
        if args.mode == "test-upload":
            create.append("--prerelease")
        gh.run(*create)
        release = gh.release(tag)
        if release is None:
            raise RuntimeError("Created draft is not visible; retain this tag and retry")
    elif args.mode == "test-upload" and not release["draft"]:
        raise RuntimeError("Test tag is already published; refusing modification")
    route = "repos/" + REPOSITORY + "/releases/" + str(release["id"])
    verified = []
    for file, _ in assets + [(sums, sha256(sums))]:
        if not any(a["name"] == file.name for a in release["assets"]):
            if not release["draft"]:
                raise RuntimeError("Missing asset on published release; refusing modification")
            gh.run("release", "upload", tag, str(file), "--repo", REPOSITORY)
            release = gh.api(route)
        verified.append(verify_asset(gh, release, file.name, file, out / "downloaded",
                                     force_download=args.mode == "test-upload"))
    receipt["assets"] = verified
    if args.mode == "upload" and args.publish and release["draft"]:
        gh.run("release", "edit", tag, "--repo", REPOSITORY, "--draft=false", "--latest")
        release = gh.api(route)
        if release["draft"]:
            raise RuntimeError("Release is still draft after publish")
    receipt.update(status="pass", release_url=release["html_url"],
                   release_id=release["id"], draft=release["draft"],
                   prerelease=release["prerelease"],
                   token_scope="Upload proved for this repository; full scope not inspected",
                   cli_login_changed=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="mode", required=True)
    for mode in ("test-upload", "upload"):
        p = sub.add_parser(mode)
        p.add_argument("--credential-file", default=str(CREDENTIAL))
        p.add_argument("--output-dir", required=True)
        if mode == "test-upload":
            p.add_argument("--tag", help="Reuse the recorded tag when resuming")
        else:
            for option in ("version", "ci-sha", "package", "sha256", "notes"):
                p.add_argument("--" + option, required=True)
            p.add_argument("--extra-asset", nargs=2, action="append", metavar=("PATH", "SHA256"),
                           help="Additional protected release asset; repeat for each product")
            p.add_argument("--publish", action="store_true", help="Publish only after asset verification")
    args = parser.parse_args()
    receipt = {"status": "running", "commands": []}
    try:
        execute(args, receipt)
        code = 0
    except Exception as error:
        # Never stringify credential data or subprocess environment.
        message = str(error)
        message = re.sub(r"(?:github_pat_|ghp_)[A-Za-z0-9_]+", "[REDACTED]", message)
        receipt.update(status="failed", error_type=type(error).__name__, error=message)
        code = 1
    report = Path(args.output_dir).resolve() / "upload-verification.json"
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(json.dumps(receipt, ensure_ascii=False, indent=2), encoding="utf-8")
    summary = {k: v for k, v in receipt.items() if k != "commands"}
    summary.update(report=str(report), exit_status=code)
    print(json.dumps(summary, ensure_ascii=False, indent=2))
    return code


if __name__ == "__main__":
    sys.exit(main())
