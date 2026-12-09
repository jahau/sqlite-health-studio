#!/bin/sh
# Rebuilds the synthetic demo database, the example reports and the screenshots.
# Screenshots are rendered from the real UI with Avalonia's headless platform and Skia; see docs/screenshots.md.
set -eu
cd "$(dirname "$0")/.."

dotnet run --project tools/SqliteHealthStudio.DevTools -c Release -- demo-db examples/demo.sqlite
sh scripts/update-examples.sh
dotnet run --project tools/SqliteHealthStudio.DevTools -c Release -- screenshots examples/demo.sqlite docs/screenshots
