# Second seat on Linux

> **Not released yet.** Neither program has run on a real Linux so far, so there are no ready files. [Build them](#building-it) if you want to be the first, and please tell in
> [Issues](https://github.com/Denuver/second-seat-online/issues) what happened.

There are two programs, each a single file. Either works with the other side on Windows or Linux.

| | For | Needs |
|---|---|---|
| `second-seat-connect` | the friend, who plays on somebody else's PC | a 64-bit Linux with a desktop |
| `second-seat-host` | the owner of the PC with the games | a 64-bit Linux with a graphics card and [Docker Engine](https://docs.docker.com/engine/install) |

Both open as a page in your browser that only your own account on this PC can use. English at first, Russian with one click.

## The host

A friend plays on your PC while you go on using it. They get a desktop of their own, made by [Wolf](https://github.com/games-on-whales/wolf) in Docker, with the games you gave them and nothing else.

1. Install Docker Engine. Docker Desktop and the Docker from snap will not do. Then let your account use it: `sudo usermod -aG docker $USER`, sign out and in again.
2. With an NVIDIA card, install the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit) as well.
3. Unpack the archive and start `./second-seat-host`. Add a game and press **Open for a friend**. The first time it downloads a few gigabytes.
4. Send your friend the ID of the network you share, and the password.

If a firewall is on, let your friend in at 47900, 47984, 47989 and 48010 (TCP), and 47901 and 47998-48000 (UDP). Over the internet you both need a shared network such as ZeroTier or Tailscale; Radmin VPN does not exist for Linux.

### What your friend can reach

- **Games**: only the folders you gave. What they change is kept apart, in `~/.local/share/SecondSeat/changes`; your files stay as they are. Do not update a game while the seat is open.
- **Your files and programs**: not visible to them.
- **Your network**: this PC and the devices at home are closed to them, the internet is open.
- **Your ports**: answer only the address that has shown the password.

### What it cannot do

- **Windows games** run only through a Steam of the friend's own: choose **Their own Steam** in the panel. This mode protects your PC less, because Steam needs more rights to build its own sandbox. Use it only for people you trust.
- **Being in the `docker` group is as good as being root.** That is how Docker works, and it is true for every program you run.
- No gamepads, no window onto your friend's screen, and no playing together over 127.0.0.1 as on Windows.
- It does not update itself.

`./second-seat-host --remove` takes away everything it has made, your friend's saves as well. The images stay in Docker; `docker image prune -a` removes all images that nothing uses, those of other programs too.

## The friend's program

Unpack the archive, start `./second-seat-connect`, enter the ID and the password. The first time it fetches [Moonlight](https://github.com/moonlight-stream/moonlight-qt) (54 MB) and checks it. `--text` keeps it in the terminal, `--menu` adds it to the menu of applications.

## What has been tried

Only by automatic checks so far, with stand-ins for Docker, Wolf and Moonlight: signing in, the line, the panel, opening and closing the seat, what the friend's
containers are allowed. **Nobody has played a real game with either program yet.** Reports are welcome in [Issues](https://github.com/Denuver/second-seat-online/issues).

## Building it

`sh linux/pack.sh` with the .NET 11 SDK puts both archives into `out`. The tests: `linux/test` with stand-ins for Docker, Wolf and Moonlight, `linux/test/real.sh` with the real ones.
