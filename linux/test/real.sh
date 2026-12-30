#!/bin/bash
# The host with the real Docker, the real Wolf and the real Moonlight: real.sh <second-seat-host> <second-seat-connect> <folder for pictures>
# Needs a Linux where this account may use Docker, xvfb and imagemagick. Leaves nothing running.
set -u; host=$(realpath "$1"); friend=$(realpath "$2"); out=$(realpath "$3"); work=$(mktemp -d "$HOME/seat-real.XXXX"); bad=0; export SECOND_SEAT_HOME=$work/home SECOND_SEAT_NO_BROWSER=1; mkdir -p "$work/home" "$work/friend" "$work/games/It's a Game"
is() { if [ "$1" = 0 ]; then echo "ok   $2"; else echo "FAILED $2"; bad=$((bad+1)); fi; }
no() { if "$@" >/dev/null 2>&1; then return 1; fi; }
until_ok() { local n=$1; shift; for _ in $(seq "$n"); do "$@" >/dev/null 2>&1 && return 0; sleep 1; done; return 1; }

seen() { convert "$1" -colorspace gray -format '%[fx:standard_deviation>0.02?"yes":"no"]' info: | grep -q yes; } # one colour all over is no picture

game="$work/games/It's a Game/start me.sh"; cat > "$game" <<'G'
#!/bin/bash
cd "$(dirname "$0")"; echo "changed by the friend" > saved.txt; echo spoiled >> data.txt
xsetroot -solid '#36d399' 2>/dev/null || true; exec xfce4-terminal --disable-server --fullscreen --hide-scrollbar -x bash -c 'echo; echo "   THE GAME IS RUNNING"; sleep 900'
G
chmod 755 "$game"; echo original > "$work/games/It's a Game/data.txt"; "$host" --add "$game" "$work/games/It's a Game" "It's a Game"; is $? "a game is given"
python3 -m http.server 8099 --directory "$work/games" >/dev/null 2>&1 & web=$!

"$host" --text > "$work/host.txt" 2>&1 & h=$!
opened() { grep -q "^Password: " "$1"; }; ready() { until_ok 420 sh -c "grep -q '^Password: ' '$1' || ! kill -0 $2" && opened "$1"; } # it does not wait for a program that has given up
ready "$work/host.txt" $h; is $? "the place opens with the real Docker and the real Wolf"; cat "$work/host.txt"
if grep -q "^Password: " "$work/host.txt"; then
  password=$(sed -n 's/^Password: //p' "$work/host.txt"); id=$(sed -n 's/^ID: \([0-9 ]*[0-9]\).*/\1/p' "$work/host.txt" | head -1)

  echo "== the friend's network"; docker logs second-seat-net
  tiny=$(docker inspect -f '{{.Config.Image}}' second-seat-net); gw=$(docker network inspect -f '{{(index .IPAM.Config 0).Gateway}}' second-seat); mine=$(hostname -I | tr ' ' '\n' | grep -v : | grep .)
  inside() { docker run --rm --network container:second-seat-net "$tiny" "$@"; }
  docker run --rm --network second-seat "$tiny" wget -q -T 4 -O /dev/null "http://$gw:8099/"; is $? "without our ways a container would reach this PC, so the next lines mean something"
  for a in $mine; do no inside wget -q -T 4 -O /dev/null "http://$a:8099/"; is $? "the friend cannot reach this PC at $a"; done
  wolf=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' second-seat-wolf); no inside nc -w 3 "$wolf" 47989 -e true; is $? "nor Wolf itself"
  inside wget -q -T 15 -O /dev/null http://example.com/; is $? "but the internet, names included"
  for p in 47984 47989 48010; do no timeout 4 bash -c "exec 3<>/dev/tcp/127.0.0.1/$p; echo x >&3; read -r -t 3 -N 1 -u 3 z"; is $? "port $p does not answer without the password"; done

  echo "== the friend, with the real Moonlight"
  Xvfb :7 -screen 0 1280x720x24 >/dev/null 2>&1 & x=$!; sleep 1
  (export SECOND_SEAT_HOME=$work/friend DISPLAY=:7 LIBGL_ALWAYS_SOFTWARE=1 SDL_AUDIODRIVER=dummy XDG_RUNTIME_DIR=$work/friend; unset WAYLAND_DISPLAY; echo "$password" | "$friend" --text "$id") > "$work/friend.txt" 2>&1 & f=$!
  visit() { docker ps -q --filter 'name=^/?SecondSeat_[0-9]+$' | grep .; }
  until_ok 150 visit; is $? "the friend gets in, and their desktop starts"; v=$(visit | head -1)
  if [ -n "$v" ]; then
    until_ok 60 docker exec "$v" pgrep xfdesktop; is $? "Xfce is running"; sleep 12; import -display :7 -window root "$out/1-desktop.png"; seen "$out/1-desktop.png"; is $? "the friend sees a picture, not a black screen"
    docker exec "$v" ls -l /usr/share/applications/second-seat /games/1; docker exec "$v" sh -c 'grep -E "^(Cap(Eff|Bnd)|NoNewPrivs|Uid)" /proc/$(pgrep -o xfdesktop)/status'
    as() { docker exec -u retro "$v" "$@"; }
    [ "$(docker exec "$v" id -u retro)" = "$(id -u)" ]; is $? "the friend's programs run under the owner's number, not as root"
    docker exec "$v" grep -q '^NoNewPrivs:.1' /proc/1/status; is $? "and can never get more rights"
    no docker exec "$v" mknod /tmp/k c 13 64; is $? "not even root there can make itself a keyboard device"
    no docker exec "$v" ls /var/run/docker.sock; is $? "Docker is out of reach"; no docker exec "$v" ls "$HOME/seat-real"* "$work"; is $? "and so are the owner's folders"
    docker exec "$v" sh -c 'ls /dev/input /dev/uinput 2>&1' | sed 's/^/     /'
    docker inspect -f '     sound: {{range .Mounts}}{{.Type}} {{.Destination}}, {{end}}' second-seat-sound # one folder of its own, and an empty one that the image asks for
    [ "$(docker inspect -f '{{.HostConfig.NetworkMode}} {{.HostConfig.CapDrop}} {{.HostConfig.ReadonlyRootfs}} {{.HostConfig.SecurityOpt}}' second-seat-sound)" = "none [ALL] true [no-new-privileges:true label=disable]" ] && [ "$(docker inspect -f '{{range .Mounts}}{{if eq .Type "bind"}}{{.Destination}} {{end}}{{end}}' second-seat-sound)" = "/sound " ]; is $? "the sound server can do nothing but sound"; docker exec -u retro "$v" sh -c 'pactl info || ls -l $PULSE_SERVER' 2>&1 | head -4; docker exec second-seat-wolf sh -c 'pactl list short sinks' ; docker exec second-seat-wolf pactl list short sinks | grep -q virtual_sink; is $? "and Wolf uses it for the friend"
    docker exec -d -u retro -e DISPLAY=:0 -e HOME=/home/retro "$v" "/games/1/start me.sh"; until_ok 20 as test -f /games/1/saved.txt; is $? "the game starts and can write into its folder"; sleep 5; import -display :7 -window root "$out/2-game.png"; seen "$out/2-game.png" && [ "$(compare -metric AE -fuzz 8% "$out/1-desktop.png" "$out/2-game.png" null: 2>&1 | awk '{ printf "%d", $1 }')" -gt 20000 ]; is $? "and the game, once it runs"
    [ "$(cat "$work/games/It's a Game/data.txt")" = original ] && [ ! -e "$work/games/It's a Game/saved.txt" ]; is $? "the owner's game is untouched all the same"
    sleep 45; inside wget -q -T 15 -O /dev/null http://example.com/; is $? "the friend's internet still works after a while"; kill -0 $f; ! grep -q "Connection terminated\|No video received" "$work/friend.txt"; is $? "and they are still connected"
  fi
  # The pictures go into the log as well, small: so they can be looked at without fetching anything.
  for p in "$out"/*.png; do [ -e "$p" ] || continue; echo "PICTURE $(basename "$p")"; convert "$p" -resize 1024x576 -quality 55 jpg:- | base64 -w 4000 | sed 's/^/PIC:/'; done
  echo "== the friend's program"; grep -v -E "WoL|nal_unit|VDPAU|Executing request|libva" "$work/friend.txt" | tail -60; kill $f 2>/dev/null; wait $f 2>/dev/null; kill $x
  echo "== Wolf"; docker logs second-seat-wolf 2>&1 | grep -v DEBUG | tail -60; [ -n "$v" ] && { echo "== the desktop"; docker logs "$v" 2>&1 | tail -40; }
fi
kill $h; wait $h; is $? "the place closes"; [ -z "$(docker ps -aq --filter name=second-seat --filter name=SecondSeat)" ] && [ -z "$(docker volume ls -q --filter name=second-seat)" ]; is $? "and nothing is left running"
# The friend leaves a link where Wolf expects its own folder, and the evening ends abruptly.
kept=$(sudo find "$work/home/SecondSeat/wolf" -maxdepth 2 -mindepth 2 -name "Second seat" | head -1); if [ -n "$kept" ]; then sudo ln -sfn / "$kept/udev"; "$host" --text > "$work/again.txt" 2>&1 & h=$!; ready "$work/again.txt" $h; is $? "it opens a second time"; sudo test ! -L "$kept/udev"; is $? "a link the friend has left is gone"; kill $h; wait $h; fi
"$host" --remove && [ ! -e "$work/home/SecondSeat/wolf" ] && [ ! -e "$work/home/SecondSeat/changes" ]; is $? "everything it has made can be taken away"; kill $web; echo "== log"; cat "$work/home/SecondSeat/host.log"
rm -rf "$work"; [ $bad = 0 ] && echo "The real host works." || { echo "FAILED: $bad"; exit 1; }
