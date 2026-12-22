#!/bin/zsh
# Builds the Windows app on this Mac and zips it: out/Klzzangi-Windows-<version>.zip
# Names inside the zip stay in English: Windows shows a zip with Korean names from macOS as empty.
# The speech model (488 MB) is not in the zip; the app downloads it once on first start.
set -e
export PATH=$HOME/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
cd "$(dirname "$0")"
dotnet test tests/Klzzangi.Tests --nologo -v q
rm -rf out/Klzzangi
dotnet publish src/Klzzangi -c Release -p:SelfContained=true -o out/Klzzangi --nologo -v q
# Only Windows x64 is needed.
for d in out/Klzzangi/runtimes/*; do [[ $d == */win-x64 || $d == */noavx ]] || rm -rf $d; done
for d in out/Klzzangi/runtimes/noavx/*; do [[ $d == */win-x64 ]] || rm -rf $d; done
rm -f out/Klzzangi/*.xml
tools/licenses.sh "out/Klzzangi/THIRD-PARTY-LICENSES.txt"
v=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/Klzzangi/Klzzangi.csproj)
rm -f "out/Klzzangi-Windows-$v.zip"
(cd out && zip -qr -X "Klzzangi-Windows-$v.zip" Klzzangi)
ls -la "out/Klzzangi-Windows-$v.zip"
