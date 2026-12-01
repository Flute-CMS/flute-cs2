#!/usr/bin/env bash
# The C# targets: tests of the bridge and of every built-in module -> Release ->
# dist/FluteCS2Connect_{cssharp,swiftly}_<version>.zip (CI names them flute-cs2-*). A warning fails the build.
# No dotnet on this machine: docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 ./build.sh
# The native Metamod target needs hl2sdk and the Steam Runtime 3 container (see metamod/README.md); its
# engine-free logic is tested anywhere with metamod/Makefile.tests and ext/Makefile.tests.
#
#   ./build.sh            # version from Directory.Build.props
#   ./build.sh 1.2.3      # explicit version (CI passes the tag)
set -euo pipefail
cd "$(dirname "$0")"

DOTNET="${DOTNET:-dotnet}"
VERSION_ARG=()
if [[ -n "${1:-}" ]]; then VERSION_ARG=("-p:Version=${1#v}"); fi

for tests in core/FluteConnect.Core.Tests/*.csproj modules/*/tests/*.csproj; do
  "$DOTNET" test "$tests" -c Release --nologo -warnaserror
done
# ${arr[@]+...}: bash 3.2 (macOS default) chokes on an empty array under `set -u`.
"$DOTNET" build cssharp/FluteConnect.CSSharp.csproj -c Release --nologo -warnaserror ${VERSION_ARG[@]+"${VERSION_ARG[@]}"}
"$DOTNET" build swiftly/FluteConnect.Swiftly.csproj -c Release --nologo -warnaserror ${VERSION_ARG[@]+"${VERSION_ARG[@]}"}

ls -la dist/
