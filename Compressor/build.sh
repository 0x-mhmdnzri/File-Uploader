#!/usr/bin/env bash
# CI-style gate: restore, format check, Release build (warnings are errors), tests.
# Usage: ./build.sh [--slow]   (--slow also runs [Trait("Category","Slow")] tests, e.g. >2 GB streams)
set -euo pipefail
cd "$(dirname "$0")"

filter="Category!=Slow"
[[ "${1:-}" == "--slow" ]] && filter=""

dotnet restore Compressor.sln
dotnet format Compressor.sln --verify-no-changes --no-restore
dotnet build Compressor.sln -c Release --no-restore
dotnet test Compressor.sln -c Release --no-build ${filter:+--filter "$filter"}
