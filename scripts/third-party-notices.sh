#!/usr/bin/env bash
# Generate THIRD-PARTY-NOTICES.txt for the release binaries.
#
# Usage: bash scripts/third-party-notices.sh OUT_FILE
#
# Run `dotnet restore --locked-mode` first. The script reads obj/project.assets.json of the
# desktop app and the CLI, takes every NuGet package that puts files into a published
# win-x64, linux-x64 or osx-arm64 build (runtime, native or resource assets; build-only
# packages such as Avalonia.BuildServices are skipped), and writes for each of them:
#
#   - the licence and notice files the package itself contains (LICENSE*, THIRD-PARTY-NOTICES*,
#     NOTICE*, the nuspec <license type="file">), so bundled native code (Skia, HarfBuzz, ANGLE,
#     SQLite and their dependencies) keeps its own copyright lines;
#   - otherwise the nuspec copyright and the standard text of its licence expression from
#     licenses/ (only MIT and Apache-2.0 are accepted; anything else stops the script).
#
# It adds the LICENSE.TXT and THIRD-PARTY-NOTICES.TXT of the .NET runtime packs that
# self-contained publishing bundles, and the SIL Open Font License of the Inter font that
# Avalonia.Fonts.Inter embeds. Output is sorted, uses LF line endings and does not depend on
# the machine, apart from the runtime pack version the installed SDK selects.
# Runs in Linux and Git Bash; needs Python 3.8+.
set -euo pipefail

if [ "$#" -ne 1 ]; then
    echo "usage: bash scripts/third-party-notices.sh OUT_FILE" >&2
    exit 2
fi
out=$1
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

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

"$python" -I - "$root" "$out" <<'PY'
import hashlib
import json
import os
import re
import sys

root, out = sys.argv[1:3]
RIDS = ["linux-x64", "osx-arm64", "win-x64"]
PROJECTS = ["src/SqliteHealthStudio.App", "src/SqliteHealthStudio.Cli"]
TEMPLATES = {"MIT": "MIT.txt", "Apache-2.0": "Apache-2.0.txt"}
NOTICE_FILE = re.compile(
    r"^(licen[cs]e|copying|notice|third[-_ ]?party[-_ ]?notices?|thirdpartynotices)(\.(txt|md))?$",
    re.IGNORECASE,
)


def fail(message):
    sys.exit(f"error: {message}")


def read_text(path):
    try:
        with open(path, "rb") as f:
            data = f.read()
    except OSError as e:
        fail(f"cannot read {path}: {e.strerror}")
    text = data.decode("utf-8-sig", errors="replace").replace("\r\n", "\n").replace("\r", "\n")
    return text.strip("\n") + "\n"


def version_of_project():
    props = read_text(os.path.join(root, "Directory.Build.props"))
    m = re.search(r"<Version>([^<]+)</Version>", props)
    if not m:
        fail("no <Version> in Directory.Build.props")
    return m.group(1)


def shipped(assets):
    for key in ("runtime", "native", "runtimeTargets", "resource"):
        for path in assets.get(key, {}):
            if not path.endswith("/_._"):
                return True
    return False


packages = {}  # (name, version) -> package directory
runtime_packs = {}  # (name, version) -> package directory
for project in PROJECTS:
    assets_path = os.path.join(root, project, "obj", "project.assets.json")
    if not os.path.exists(assets_path):
        fail(f"{assets_path} not found; run dotnet restore first")
    with open(assets_path, encoding="utf-8") as f:
        assets = json.load(f)
    folders = list(assets["packageFolders"])
    if not folders:
        fail(f"no package folder in {assets_path}")
    folder = folders[0]
    for rid in RIDS:
        target = assets["targets"].get(f"net10.0/{rid}")
        if target is None:
            fail(f"{assets_path} has no net10.0/{rid} target; check RuntimeIdentifiers")
        for key, lib in target.items():
            if lib.get("type") != "package" or not shipped(lib):
                continue
            name, version = key.split("/")
            packages[(name, version)] = os.path.join(folder, assets["libraries"][key]["path"])
    framework = assets["project"]["frameworks"]["net10.0"]
    for dep in framework.get("downloadDependencies", []):
        name = dep["name"]
        if any(name == f"Microsoft.NETCore.App.Runtime.{rid}" for rid in RIDS):
            version = dep["version"].strip("[]").split(",")[0].strip()
            runtime_packs[(name, version)] = os.path.join(folder, name.lower(), version)

if len(runtime_packs) != len(RIDS):
    fail(f"expected the .NET runtime packs for {RIDS}, found {sorted(runtime_packs)}")


def nuspec_fields(directory, name):
    nuspec = read_text(os.path.join(directory, f"{name.lower()}.nuspec"))
    lic = re.search(r"<license\s+type=\"(expression|file)\"[^>]*>([^<]+)</license>", nuspec)
    copyright_ = re.search(r"<copyright>([^<]*)</copyright>", nuspec)
    authors = re.search(r"<authors>([^<]*)</authors>", nuspec)
    url = re.search(r"<projectUrl>([^<]*)</projectUrl>", nuspec)
    return {
        "license_type": lic.group(1) if lic else None,
        "license": lic.group(2).strip() if lic else None,
        "copyright": (copyright_.group(1).strip() if copyright_ else "")
        or ("Copyright (c) " + authors.group(1).strip() if authors else ""),
        "url": url.group(1).strip() if url else "",
    }


def notice_files(directory, license_file):
    names = sorted(n for n in os.listdir(directory) if NOTICE_FILE.match(n))
    if license_file and license_file not in names:
        names.insert(0, license_file)
    return names


texts = {}  # sha256 -> {"text", "users", "title"}


def add_text(text, user, title):
    digest = hashlib.sha256(text.encode("utf-8")).hexdigest()
    entry = texts.setdefault(digest, {"text": text, "users": set(), "titles": set()})
    entry["users"].add(user)
    entry["titles"].add(title)
    return digest


rows = []
by_expression = {}  # expression -> [(package label, copyright)]
for (name, version), directory in sorted(packages.items(), key=lambda kv: (kv[0][0].lower(), kv[0][1])):
    fields = nuspec_fields(directory, name)
    label = f"{name} {version}"
    licence = fields["license"] if fields["license_type"] == "expression" else "see licence file"
    files = notice_files(directory, fields["license"] if fields["license_type"] == "file" else None)
    if files:
        for file_name in files:
            add_text(read_text(os.path.join(directory, file_name)), label, f"{file_name} from the {name} package")
    elif fields["license_type"] == "expression":
        if fields["license"] not in TEMPLATES:
            fail(f"{label}: licence expression {fields['license']!r} has no reviewed text in licenses/")
        if not fields["copyright"]:
            fail(f"{label}: no copyright in its nuspec")
        by_expression.setdefault(fields["license"], []).append((label, fields["copyright"], fields["url"]))
    else:
        fail(f"{label}: no licence information")
    if name == "Avalonia.Fonts.Inter":
        add_text(read_text(os.path.join(root, "licenses", "Inter-OFL-1.1.txt")), label + " (embedded Inter font)",
                 "Inter font, SIL Open Font License 1.1")
        licence += "; embedded Inter font: OFL-1.1"
    rows.append((label, licence, fields["copyright"]))

runtime_rows = []
for (name, version), directory in sorted(runtime_packs.items()):
    for file_name in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
        add_text(read_text(os.path.join(directory, file_name)), f"{name} {version}", f"{file_name} of the .NET runtime")
    runtime_rows.append(f"{name} {version}")

version = version_of_project()
lines = []
w = lines.append
w(f"sqlite-health-studio {version}: third-party notices")
w("=" * 72)
w("")
w("sqlite-health-studio is MIT-licensed (see LICENSE). The release archives contain")
w("self-contained builds of the desktop app (SqliteHealthStudio) and the command-line tool")
w("(sqlite-health). They bundle the .NET runtime and the NuGet packages listed below, some of")
w("which contain native libraries (SQLite as e_sqlite3, Skia, HarfBuzz, ANGLE on Windows).")
w("Their licences and copyright notices are reproduced in this file, as their licences")
w("require for binary distribution. None of them is copyleft.")
w("")
w("This file is generated by scripts/third-party-notices.sh from the restored packages")
w("for win-x64, linux-x64 and osx-arm64; each archive contains the same file.")
w("")
w("1. .NET runtime (bundled by self-contained publishing; MIT, with the third-party")
w("   notices of the code the runtime includes)")
w("")
for row in runtime_rows:
    w(f"   - {row}")
w("")
w("2. NuGet packages")
w("")
for label, licence, copyright_ in rows:
    w(f"   - {label}: {licence}")
    if copyright_:
        w(f"     {copyright_}")
w("")
w("3. Copyright notices for packages that state their licence as an SPDX expression")
w("   (the licence text follows each list)")
for expression in sorted(by_expression):
    w("")
    w("-" * 72)
    w(f"{expression}")
    w("-" * 72)
    w("")
    for label, copyright_, url in by_expression[expression]:
        w(f"{label}{' (' + url + ')' if url else ''}")
        w(f"  {copyright_}")
    w("")
    w(read_text(os.path.join(root, "licenses", TEMPLATES[expression])).rstrip("\n"))
w("")
w("4. Licence and notice files shipped in the packages and runtime packs")
ordered = sorted(texts.values(), key=lambda e: (sorted(e["users"])[0].lower(), sorted(e["titles"])[0]))
for entry in ordered:
    w("")
    w("=" * 72)
    w("; ".join(sorted(entry["titles"])))
    w("Used by: " + ", ".join(sorted(entry["users"], key=str.lower)))
    w("=" * 72)
    w("")
    w(entry["text"].rstrip("\n"))
w("")

os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(lines))
print(f"{out}: {len(rows)} packages, {len(runtime_rows)} runtime packs, {len(texts)} licence and notice files")
PY
