# second-seat online

**English** · [Русский](README.ru.md)

![You play at your desk, your friend plays on your PC from theirs](media/hero.png)

**Your friend plays on your Windows 11 PC from their own computer, while you go on playing at yours.** They type in an ID and a password
and get a desktop of their own with the games you gave them. Your screen, your files and your accounts stay yours.

[**Download**](../../releases/latest) · [Getting started](#getting-started) · [What your friend can reach](#what-your-friend-can-reach) · [Limits](#limits)

Built on [cziberpv/second-seat](https://github.com/cziberpv/second-seat), which found out how to run a second desktop next to yours with what Windows
already has. This project adds the way over the network. It is a hobby project, published as is.

## What it does

- **Two people at once.** Your friend plays in a Windows session of their own. Their windows, sound, mouse and keyboard never get into yours.
- **ID and password.** No account to register, no server of ours in between.
- **Only the games you give them.** Everything else is closed: other disks, your profile, your programs, the devices in your home.
- **You come first.** Their games get a share of the processor, wait behind yours on the graphics card and draw no more frames than they can see. You can pause them, close them, or watch your friend's screen.
- **A Steam of their own,** next to yours, at the same time.
- **The same game together.** Make a copy for your friend, start yours, and play over the network on one PC.
- **A short way.** The two programs look for a direct connection by themselves, with a VPN such as Mullvad in the way, too, and fit the picture to the internet.
- **English and Russian.** The switch is at the top of every window.
- **Linux as well,** on either side. The host for Linux is younger and does less: see [LINUX.md](LINUX.md).

## How it looks

| The control panel | What your friend sees |
|---|---|
| ![Control panel](media/panel.png) | ![The friend's desktop](media/desktop.png) |

| The setup | Your friend's program |
|---|---|
| ![Setup](media/setup.png) | ![Joining with an ID and a password](media/join.png) |

All names, IDs and passwords in the pictures are made up, and the game window is drawn.

## Getting started

**You**, with Windows 11 Pro and the games:

1. Run `SecondSeatSetup.exe` and choose **From their own computer**. It downloads [Sunshine](https://github.com/LizardByte/Sunshine), 38 MB, and checks it.
2. In the control panel add games, or press **Add Steam**.
3. Press **Open for a friend**. The first time takes some minutes: your disks are being closed to them.
4. Press **Copy all** and send your friend the message, together with `SecondSeatConnect.exe`.

**Your friend** starts `SecondSeatConnect.exe`. Nothing gets installed. The first time it downloads [Moonlight](https://github.com/moonlight-stream/moonlight-qt), 37 MB.
Then they paste your message and press **Play**. To leave: `Ctrl + Alt + Shift + Q`.

In the same home that is all. Over the internet you both need the same Radmin VPN, ZeroTier or Tailscale network, so that the programs can find each other;
the game itself then takes the shortest way it finds.

**Your friend on Linux** (x86-64) takes `second-seat-connect-linux-x64.tar.gz` instead:

```sh
tar xzf second-seat-connect-linux-x64.tar.gz
./second-seat-connect/second-seat-connect
```

It opens as a page in their browser that only their own PC can reach, and fetches Moonlight by itself. `--text` keeps it in the terminal, `--menu` adds it to the applications menu.
It does not update itself; when your version is newer, it says so.

**Your own PC runs Linux?** Then you need `second-seat-host-linux-x64.tar.gz` and Docker: see [LINUX.md](LINUX.md). The rest of this page is about Windows.

**The same game together:** press **Own copy** next to the game, start yours, host a network game, and let your friend join `127.0.0.1`.

## How it works

```mermaid
flowchart LR
  subgraph FRIEND["Your friend's PC"]
    C["<b>SecondSeatConnect</b>"] --> M["Moonlight"]
  end
  subgraph HOST["Your PC"]
    G["<b>Door</b><br/>ID and password"]
    subgraph CHILD["Child session, account SeatGuest"]
      S["Sunshine"] --- D["Their desktop and games"]
    end
    subgraph YOU["Your session"]
      P["<b>Control panel</b>"] --- Y["Your games"]
    end
  end
  C -- "TLS, proof of the password" --> G
  M <-- "<b>line</b>: picture, sound, input<br/>UDP, AES-256-GCM" --> S
```

- **The session.** Windows can run one *child session* next to yours. No patched system files, no drivers.
- **The door.** The password never travels; both sides prove that they know it, and the proof covers the host's certificate, so nobody in between can pretend to be your PC.
- **The line.** One encrypted UDP channel for picture, sound and input. It tries several ways, measures them, takes the fastest steady one and changes over when it dies. Input and sound are sent twice.
- **The fence.** Before anybody is let in, the service tries in your friend's name to open what should be closed. If anything opens, the seat stays closed and the panel names the folder.

More, with every file and what it does: [ONLINE.md](ONLINE.md), in Russian for now.

## What your friend can reach

| | |
|---|---|
| Games you gave | Read only. A copy made for them, or their own Steam, they can change |
| Other disks, your profile, your programs | Closed by the permissions of a separate account without administrator rights, file by file where necessary |
| Explorer, command line, registry, task manager | Not there, and ended when started in some other way |
| Your router and other devices at home | Closed by a firewall rule for that account |
| Programs that listen inside your PC, such as Steam or Discord | Closed. Only your own copy of a game you gave them is open |
| Getting in without the password | Five wrong ones, and that address waits five minutes. The video ports open only for whoever has proved the password |

The list of programs stops an ordinary person, not a determined attacker. The real border is the account and the closed disks. **Let in people you trust.**
You can see their screen, and their program tells them so.

## What has been tried

| | |
|---|---|
| With a real friend over the internet | Signing in, the direct line, closing the disks, the frame limit, the friend's program updating itself, the window with their screen |
| Only by tests so far | Two complete Steams at once, the friend's desktop, own copies and playing the same game together, the way past Mullvad, the gamepad. The programs for Linux: see [LINUX.md](LINUX.md#what-has-been-tried) |

About 250 automatic checks run in `tests\online.cmd`, `tests\input.cmd` and `tests\look.cmd`. Tried on one PC with an RTX 3060; reports from others are welcome.

## Limits

- One friend at a time: Windows allows one child session.
- Windows 11 Pro. Other editions have not been tried.
- One graphics card for two games. Two heavy ones will slow each other down.
- Games with a kernel anti-cheat may refuse to run, and how they take an open seat while *you* play has not been tried. Do not risk your account.
- The frame limit works on NVIDIA cards only.
- Your friend's gamepad needs the ViGEmBus driver, which is no longer maintained. It is off by default.
- Drives with exFAT or FAT32 cannot be closed. The panel warns you.
- The files are not signed, so Windows warns about an unknown publisher, and an antivirus may take them for something bad. If that worries you, build it yourself.
- A Windows license is meant for one user at a time. Whether this fits yours is for you to decide.

Uninstalling (Settings > Apps) gives the disks their old permissions back. The account `SeatGuest` and the folders `FriendSteam` and `FriendGames` stay.

## Building

Needs Windows 11 and Visual Studio or its Build Tools with C++. The C# parts use the compiler inside Windows.

```powershell
.\package.ps1 -Release <SecondSeatSetup.exe 0.1.1 from github.com/cziberpv/second-seat/releases>
```

The parts of the original program that need FreeRDP come out of its release, which is checked against its checksum first. The first build makes a key for signing
updates in your own Windows account, so a friend's program built by you takes updates only from you.

The programs for Linux need the .NET 11 SDK: `sh linux/pack.sh`. They share the sign-in and the line with those for Windows; their tests are in `linux/test` and run on GitHub.

A second person at the *same* PC, with their own monitor, mouse and keyboard, works as well: see [LOCAL.md](LOCAL.md).

## Something does not work?

Please write in [Issues here](https://github.com/Denuver/second-seat-online/issues), not to the author of the original program, who did not write this version. Helpful: your Windows build and the end of
`C:\ProgramData\Seat\service.log`. Take names, IP addresses and folder names you do not want to show out of it first.

## Credits and license

[MIT](LICENSE). The base is [second-seat](https://github.com/cziberpv/second-seat) by cziberpv. [Sunshine](https://github.com/LizardByte/Sunshine) and
[Moonlight](https://github.com/moonlight-stream) carry the picture; both are GPL-3.0, are not part of this repository and are downloaded from their own releases.
What else is inside: [THIRD-PARTY.txt](THIRD-PARTY.txt). Made together with [Claude](https://claude.com/claude-code).
