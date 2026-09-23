#!/bin/sh
# scripts/check-guards.sh — spec §11.9 three structural guards, executable.
# All three guards are xUnit tests (T7/T9/T19); this script chains them so a
# reviewer can verify them without running the whole suite. Brief: S1-T24.
# Usage: bash scripts/check-guards.sh   (sh.exe from Git for Windows works too)

set -e
REPO_ROOT="$(git rev-parse --show-toplevel)"
cd "$REPO_ROOT"

echo "[check-guards] 1/3 public-surface cap (N guard)"
dotnet test tests/A2lEditor.Core.Tests --nologo --verbosity quiet \
    --filter "FullyQualifiedName~A2lEditor.Core.Tests.Architecture.PublicSurfaceGuardTests"

echo "[check-guards] 2/3 unedited-block verbatim emit"
dotnet test tests/A2lEditor.Core.Tests --nologo --verbosity quiet \
    --filter "FullyQualifiedName~A2lEditor.Core.Tests.RoundTrip.SemanticEmitEquivalenceTests"

echo "[check-guards] 3/3 A2ML reconciliation"
dotnet test tests/A2lEditor.Core.Tests --nologo --verbosity quiet \
    --filter "FullyQualifiedName~A2lEditor.Core.Tests.IfData.A2mlReconciliationTests"

echo "[check-guards] ALL 3 GUARDS PASSED"
