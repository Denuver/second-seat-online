#!/bin/sh
# Builds the friend's program for Linux: out/second-seat-connect-linux-x64.tar.gz. Needs the .NET 11 SDK.
set -e; cd "$(dirname "$0")/.."; rm -rf out; dotnet publish linux/second-seat-connect.csproj -c Release -r linux-x64 -o out/program
mkdir out/second-seat; cp out/program/second-seat-connect LICENSE out/second-seat/; chmod 755 out/second-seat/second-seat-connect
cat > out/second-seat/README.txt <<'T'
Second seat for Linux: play on a friend's PC.
Start it from this folder:   ./second-seat-connect      It opens in your browser and fetches Moonlight the first time.
Everything else:             ./second-seat-connect --help      https://github.com/Denuver/second-seat-online

Second seat для Linux: играть на ПК друга.
Запуск из этой папки:        ./second-seat-connect      Откроется в браузере, в первый раз скачает Moonlight.
T
tar -C out --owner=0 --group=0 --numeric-owner -czf out/second-seat-connect-linux-x64.tar.gz second-seat; ls -l out/*.tar.gz; (cd out && sha256sum second-seat-connect-linux-x64.tar.gz)
