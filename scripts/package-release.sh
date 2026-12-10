#!/usr/bin/env bash
# Package the release archives and SHA256SUMS from the CI build artifacts.
#
# Usage: bash scripts/package-release.sh ARTIFACTS_DIR OUT_DIR [PLATFORM...]
#
# ARTIFACTS_DIR is what `gh run download RUN_ID -D ARTIFACTS_DIR -p 'sqlite-health-studio-*'`
# writes for a CI run (one subdirectory per artifact):
#
#   sqlite-health-studio-windows-x64/    sqlite-health.exe, SqliteHealthStudio.exe and their files
#   sqlite-health-studio-linux-x64/      sqlite-health, SqliteHealthStudio and their files
#   sqlite-health-studio-macos-arm64/    sqlite-health, SqliteHealthStudio and their files
#   sqlite-health-studio-third-party-notices/THIRD-PARTY-NOTICES.txt
#
# Each platform directory holds the `dotnet publish -r RID --self-contained` output of the CLI and
# of the desktop app, published into the same directory so that they share one copy of the .NET
# runtime (see .github/workflows/ci.yml). LICENSE and README.md come
# from this checkout, and the version from its Directory.Build.props, so run the script from a
# checkout of the commit that CI built.
#
# PLATFORM limits the run to some of windows-x64, linux-x64 and macos-arm64 (for a local test);
# by default all three are required. OUT_DIR must be empty or not exist. The script writes
#
#   sqlite-health-studio-VERSION-windows-x64.zip
#   sqlite-health-studio-VERSION-linux-x64.tar.gz
#   sqlite-health-studio-VERSION-macos-arm64.tar.gz
#   SHA256SUMS
#
# Each archive holds sqlite-health-studio-VERSION/ with both executables, the runtime and library
# files next to them, LICENSE, README.md and THIRD-PARTY-NOTICES.txt. The archives are reproducible:
# entries are sorted, timestamps fixed (1970-01-01 in tar, 1980-01-01 in zip), owner and group 0,
# modes 0755 for the executables (and the runtime's createdump) and 0644 otherwise, whatever the
# file system reports.
# Runs in Linux and Git Bash; needs Python 3.8+ (the archive and checksum code) and sha256sum.
set -euo pipefail

if [ "$#" -lt 2 ]; then
    echo "usage: bash scripts/package-release.sh ARTIFACTS_DIR OUT_DIR [PLATFORM...]" >&2
    exit 2
fi
artifacts=$1
out=$2
shift 2
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$root/Directory.Build.props" | head -n 1)
if [ -z "$version" ]; then
    echo "error: no <Version> found in $root/Directory.Build.props" >&2
    exit 1
fi

python=
for candidate in python3 python; do
    if "$candidate" -c 'import sys; sys.exit(sys.version_info < (3, 8))' >/dev/null 2>&1; then
        python=$candidate
        break
    fi
done
if [ -z "$python" ]; then
    echo "error: Python 3.8 or newer is required" >&2
    exit 1
fi

"$python" -I - "$root" "$artifacts" "$out" "$version" "$@" <<'PY'
import gzip
import hashlib
import io
import os
import struct
import sys
import tarfile
import zipfile

root, artifacts, out, version = sys.argv[1:5]
selected = sys.argv[5:]
NAME = "sqlite-health-studio"
PREFIX = f"{NAME}-{version}"
NOTICES = "THIRD-PARTY-NOTICES.txt"
TAR_MTIME = 0  # 1970-01-01T00:00:00Z
ZIP_DATE = (1980, 1, 1, 0, 0, 0)  # earliest date a zip entry can hold


def fail(message):
    sys.exit(f"error: {message}")


def read(path):
    try:
        with open(path, "rb") as f:
            return f.read()
    except OSError as e:
        fail(f"cannot read {path}: {e.strerror}")


def is_elf_x86_64(data):
    return data[:4] == b"\x7fELF" and data[4] == 2 and struct.unpack_from("<H", data, 18)[0] == 0x3E


def is_macho_arm64(data):
    return data[:4] == b"\xcf\xfa\xed\xfe" and struct.unpack_from("<I", data, 4)[0] == 0x0100000C


def is_macho_with_arm64(data):
    """A thin arm64 Mach-O or a universal binary with an arm64 slice (SkiaSharp, Avalonia.Native)."""
    if is_macho_arm64(data):
        return True
    if data[:4] != b"\xca\xfe\xba\xbe":
        return False
    count = struct.unpack_from(">I", data, 4)[0]
    return any(struct.unpack_from(">I", data, 8 + 20 * i)[0] == 0x0100000C for i in range(min(count, 8)))


def is_pe_x64(data):
    if data[:2] != b"MZ" or len(data) < 0x40:
        return False
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    return data[pe:pe + 4] == b"PE\0\0" and struct.unpack_from("<H", data, pe + 4)[0] == 0x8664


PLATFORMS = [
    # (asset suffix, executables, executable check, native library suffix, library check, archive type)
    ("windows-x64", ["SqliteHealthStudio.exe", "sqlite-health.exe"], is_pe_x64, ".dll", is_pe_x64, "zip"),
    ("linux-x64", ["SqliteHealthStudio", "sqlite-health"], is_elf_x86_64, ".so", is_elf_x86_64, "tar.gz"),
    ("macos-arm64", ["SqliteHealthStudio", "sqlite-health"], is_macho_arm64, ".dylib", is_macho_with_arm64, "tar.gz"),
]
known = [p[0] for p in PLATFORMS]
for s in selected:
    if s not in known:
        fail(f"unknown platform {s!r}; expected one of {known}")
platforms = [p for p in PLATFORMS if not selected or p[0] in selected]


def text_file(path):
    data = read(path)
    if b"\r\n" in data:
        fail(f"{path} has CRLF line endings; check out the repository with LF line endings")
    return data


license_text = text_file(os.path.join(root, "LICENSE"))
readme = text_file(os.path.join(root, "README.md"))
notices = text_file(os.path.join(artifacts, f"{NAME}-third-party-notices", NOTICES))
# Sections that scripts/third-party-notices.sh must have produced.
for marker in (
    f"sqlite-health-studio {version}: third-party notices",
    "THIRD-PARTY-NOTICES.TXT of the .NET runtime",
    "LICENSE.txt from the SQLite package",
    "LICENSE from the Avalonia.Angle.Windows.Natives package",
    "THIRD-PARTY-NOTICES.txt from the SkiaSharp.NativeAssets.Linux package",
    "Inter font, SIL Open Font License 1.1",
):
    if marker.encode() not in notices:
        fail(f"{NOTICES} does not contain {marker!r}; regenerate it with scripts/third-party-notices.sh")


def write_tar_gz(path, entries):
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.USTAR_FORMAT) as tar:
        for arcname, data, mode in entries:
            info = tarfile.TarInfo(arcname)
            info.size = len(data)
            info.mode = mode
            info.mtime = TAR_MTIME
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            tar.addfile(info, io.BytesIO(data))
    with open(path, "wb") as f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=f, compresslevel=9, mtime=0) as gz:
            gz.write(raw.getvalue())


def write_zip(path, entries):
    with zipfile.ZipFile(path, "w") as zf:
        for arcname, data, mode in entries:
            info = zipfile.ZipInfo(arcname, date_time=ZIP_DATE)
            info.create_system = 3  # Unix, so external_attr carries the file mode
            info.external_attr = (0o100000 | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            zf.writestr(info, data, compresslevel=9)


if os.path.isdir(out) and os.listdir(out):
    fail(f"{out} is not empty")
os.makedirs(out, exist_ok=True)

written = []
for suffix, executables, check, native_suffix, library_check, kind in platforms:
    directory = os.path.join(artifacts, f"{NAME}-{suffix}")
    if not os.path.isdir(directory):
        fail(f"{directory} not found")
    names = sorted(os.listdir(directory))
    for name in executables:
        if name not in names:
            fail(f"{directory} has no {name}")
    for name in ("SqliteHealthStudio.dll", "sqlite-health.dll", "SqliteHealthStudio.runtimeconfig.json",
                 "sqlite-health.runtimeconfig.json", "e_sqlite3" + native_suffix if suffix == "windows-x64"
                 else "libe_sqlite3" + native_suffix):
        if name not in names:
            fail(f"{directory} has no {name}; is it the output of both dotnet publish runs?")
    entries = []
    for name in names:
        path = os.path.join(directory, name)
        if os.path.isdir(path):
            fail(f"{path}: unexpected directory in the publish output")
        if name.endswith(".pdb"):
            fail(f"{path}: debug symbols do not belong in the release (publish with -p:DebugType=none)")
        data = read(path)
        if name in executables or name in ("createdump", "createdump.exe"):
            if not check(data):
                fail(f"{path} is not a {suffix} executable")
            mode = 0o755
        else:
            if name.endswith(native_suffix) and not name.endswith(".dll") and not library_check(data):
                fail(f"{path} is not a {suffix} native library")
            mode = 0o644
        entries.append((f"{PREFIX}/{name}", data, mode))
    entries += [
        (f"{PREFIX}/LICENSE", license_text, 0o644),
        (f"{PREFIX}/README.md", readme, 0o644),
        (f"{PREFIX}/{NOTICES}", notices, 0o644),
    ]
    entries.sort()
    archive = f"{PREFIX}-{suffix}.{kind}"
    (write_zip if kind == "zip" else write_tar_gz)(os.path.join(out, archive), entries)
    written.append(archive)
    print(f"{archive}:")
    for arcname, data, mode in entries:
        print(f"  {mode:o} {len(data):>10} {arcname}")

lines = []
for archive in sorted(written):
    digest = hashlib.sha256(read(os.path.join(out, archive))).hexdigest()
    lines.append(f"{digest}  {archive}\n")
with open(os.path.join(out, "SHA256SUMS"), "w", encoding="ascii", newline="\n") as f:
    f.writelines(lines)
print("SHA256SUMS:")
print("".join(lines), end="")
PY

cd "$out"
sha256sum --check --strict SHA256SUMS
