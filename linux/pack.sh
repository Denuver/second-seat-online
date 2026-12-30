#!/bin/sh
# Builds both programs for Linux: out/second-seat-connect-linux-x64.tar.gz for the friend, out/second-seat-host-linux-x64.tar.gz for the owner of the PC with the games.
# Needs the .NET 11 SDK.
set -e; cd "$(dirname "$0")/.."; rm -rf out
pack() { # name, project, the lines of its README
  dotnet publish "$2" -c Release -r linux-x64 -o "out/$1"; mkdir -p "out/pack/$1"; cp "out/$1/$1" LICENSE "out/pack/$1/"; chmod 755 "out/pack/$1/$1"; cat > "out/pack/$1/README.txt"
  tar -C out/pack --owner=0 --group=0 --numeric-owner -czf "out/$1-linux-x64.tar.gz" "$1"
}
pack second-seat-connect linux/second-seat-connect.csproj <<'T'
Second seat for Linux: play on a friend's PC.
Start it from this folder:   ./second-seat-connect      It opens in your browser and fetches Moonlight the first time.
Everything else:             ./second-seat-connect --help      https://github.com/Denuver/second-seat-online

Second seat для Linux: играть на ПК друга.
Запуск из этой папки:        ./second-seat-connect      Откроется в браузере, в первый раз скачает Moonlight.
T
pack second-seat-host linux/host/second-seat-host.csproj <<'T'
Second seat for Linux, the host: a friend plays on this PC while you go on using it. Needs Docker: https://docs.docker.com/engine/install
Start it from this folder:   ./second-seat-host      The control panel opens in your browser.
Everything else:             ./second-seat-host --help      https://github.com/Denuver/second-seat-online/blob/main/LINUX.md

Second seat для Linux, хост: друг играет на этом ПК, а вы за ним работаете или играете. Нужен Docker: https://docs.docker.com/engine/install
Запуск из этой папки:        ./second-seat-host      Панель управления откроется в браузере.
T
ls -l out/*.tar.gz; (cd out && sha256sum *.tar.gz)
