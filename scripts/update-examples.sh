#!/bin/sh
# Regenerates the committed example reports from examples/demo.sqlite, and the example schema comparison of
# examples/demo.sqlite with examples/demo-next.sqlite.
# Deterministic: no timestamps, no timings, no absolute paths. CI fails if the output drifts.
set -eu
cd "$(dirname "$0")/.."

cli="dotnet run --project src/SqliteHealthStudio.Cli -c Release --"
status=0
$cli examples/demo.sqlite --deterministic \
    --html examples/demo-report.html --json examples/demo-report.json >examples/demo-report.txt || status=$?
# Exit code 1 means "problems found": the demo database contains foreign key violations on purpose.
if [ "$status" -ne 1 ]; then
    echo "unexpected exit code $status" >&2
    exit 1
fi

# Exit code 1 means "differences found": demo-next.sqlite changes the schema on purpose.
for format in text json; do
    extension=$format
    [ "$format" = text ] && extension=txt
    status=0
    $cli compare-schema examples/demo.sqlite examples/demo-next.sqlite --deterministic \
        --format "$format" --output "examples/demo-schema-diff.$extension" >/dev/null || status=$?
    if [ "$status" -ne 1 ]; then
        echo "unexpected exit code $status from compare-schema" >&2
        exit 1
    fi
done
