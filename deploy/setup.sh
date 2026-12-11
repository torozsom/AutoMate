#!/usr/bin/env bash
# Resolve global.json and the shared setup code relative to this checkout.
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
exec dotnet run --file deploy/development/LocalSetup.cs
