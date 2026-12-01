#!/usr/bin/env bash
# Local build of the C# targets: core tests -> Release -> dist/Demos_{cssharp,swiftly}_<version>.zip
# The Metamod plugin (this folder) builds with AMBuild against hl2sdk on Linux — see docs/demos/README.md;
# CI (.github/workflows/ci.yml) packages all three.
#
#   ./build.sh            # version from demos.cpp GetVersion() — one number for all frameworks
#   ./build.sh 1.2.3      # explicit version
set -euo pipefail
cd "$(dirname "$0")"

DOTNET="${DOTNET:-dotnet}"
VERSION="${1:-$(grep -oE 'GetVersion\(\) *\{ *return "[^"]+"' demos.cpp | grep -oE '"[^"]+"' | tr -d '"')}"
VERSION="${VERSION#v}"

"$DOTNET" test core/Demos.Core.Tests/Demos.Core.Tests.csproj -c Release --nologo
"$DOTNET" build cssharp/Demos.CSSharp.csproj -c Release --nologo -warnaserror "-p:Version=$VERSION"
"$DOTNET" build swiftly/Demos.Swiftly.csproj -c Release --nologo -warnaserror "-p:Version=$VERSION"

ls -la dist/
