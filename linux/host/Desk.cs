using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// What the friend finds on their desktop: the games and nothing else. The image is a complete Xfce that lets one install programs and calls sudo at the start;
// ours starts without sudo, so the container can forbid every way to more rights.
static class Desk
{
    static readonly string Place = Path.Combine(Lang.Data, "desk");
    const string Inside = "/usr/share/applications/second-seat"; // desktop files from here are trusted, those in a home folder are asked about first

    // Runs as root before anything of the friend's.
    const string First = "# Second seat: what the desktop would otherwise ask sudo for\nmkdir -p /run/dbus && rm -f /run/dbus/pid && dbus-daemon --system --fork --nosyslog || true\nmkdir -p /tmp/.X11-unix && chmod 1777 /tmp/.X11-unix\n";

    const string Start = """
        #!/bin/bash
        # Second seat's desktop, in place of the one that comes with the image.
        set -e
        source /opt/gow/bash-lib/utils.sh

        function launcher() {
          export XDG_DATA_DIRS=/usr/local/share/:/usr/share/ DESKTOP_SESSION=xfce XDG_CURRENT_DESKTOP=XFCE XDG_SESSION_TYPE=x11 GDK_BACKEND=x11 QT_QPA_PLATFORM=xcb MOZ_ENABLE_WAYLAND=0 _JAVA_AWT_WM_NONREPARENTING=1 GTK_THEME=Arc-Dark:dark DISPLAY=:0
          mkdir -p "$HOME/.config/xfce4" "$HOME/Documents" "$HOME/Downloads"
          cp -r /opt/gow/xfce4/. "$HOME/.config/xfce4/"
          printf 'XDG_DESKTOP_DIR="/usr/share/applications/second-seat"\nXDG_DOCUMENTS_DIR="$HOME/Documents"\nXDG_DOWNLOAD_DIR="$HOME/Downloads"\n' > "$HOME/.config/user-dirs.dirs"
          echo 'enabled=False' > "$HOME/.config/user-dirs.conf"
          export REAL_WAYLAND_DISPLAY=$WAYLAND_DISPLAY
          unset WAYLAND_DISPLAY
          exec dbus-run-session -- bash -c '
            WAYLAND_DISPLAY=$REAL_WAYLAND_DISPLAY Xwayland :0 &
            for i in $(seq 100); do [ -S /tmp/.X11-unix/X0 ] && break; sleep 0.1; done
            for f in /usr/share/applications/second-seat/*.desktop; do gio set -t string "$f" metadata::xfce-exe-checksum "$(sha256sum "$f" | cut -d" " -f1)" 2>/dev/null || true; done
            exec startxfce4'
        }

        """;

    // The taskbar: open windows, sound, clock. No menu and nothing pinned to it.
    const string Panel = """
        <?xml version="1.1" encoding="UTF-8"?>
        <channel name="xfce4-panel" version="1.0">
          <property name="configver" type="int" value="2"/>
          <property name="panels" type="array">
            <value type="int" value="1"/>
            <property name="dark-mode" type="bool" value="true"/>
            <property name="panel-1" type="empty">
              <property name="position" type="string" value="p=8;x=0;y=0"/>
              <property name="length" type="uint" value="100"/>
              <property name="position-locked" type="bool" value="true"/>
              <property name="icon-size" type="uint" value="24"/>
              <property name="size" type="uint" value="40"/>
              <property name="plugin-ids" type="array">
                <value type="int" value="1"/><value type="int" value="2"/><value type="int" value="3"/><value type="int" value="4"/><value type="int" value="5"/>
              </property>
            </property>
          </property>
          <property name="plugins" type="empty">
            <property name="plugin-1" type="string" value="showdesktop"/>
            <property name="plugin-2" type="string" value="tasklist"/>
            <property name="plugin-3" type="string" value="separator"><property name="expand" type="bool" value="true"/><property name="style" type="uint" value="0"/></property>
            <property name="plugin-4" type="string" value="pulseaudio"/>
            <property name="plugin-5" type="string" value="clock"/>
          </property>
        </channel>

        """;

    // A plain dark background, the games as icons, no menu of programs.
    const string Back = """
        <?xml version="1.1" encoding="UTF-8"?>
        <channel name="xfce4-desktop" version="1.0">
          <property name="desktop-menu" type="empty"><property name="show" type="bool" value="false"/></property>
          <property name="windowlist-menu" type="empty"><property name="show" type="bool" value="false"/></property>
          <property name="desktop-icons" type="empty">
            <property name="style" type="int" value="2"/>
            <property name="icon-size" type="uint" value="64"/>
            <property name="file-icons" type="empty"><property name="show-home" type="bool" value="false"/><property name="show-trash" type="bool" value="false"/><property name="show-filesystem" type="bool" value="false"/><property name="show-removable" type="bool" value="false"/></property>
          </property>
        </channel>

        """;

    static string Quote(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%") + "\""; }

    // Where the game's program is for the friend: in the container a game lies in /games/<number>, so nothing of the owner's folders can be seen from there.
    public static string Run(Game g, int number) { return "/games/" + number + g.Run.Replace('\\', '/').Substring(g.Folder.Replace('\\', '/').Length); }

    // In a desktop file a backslash is written twice for the file itself and, inside quotes, twice more for the command line.
    public static string Shortcut(Game g, int number)
    {
        var run = Run(g, number); Func<string, string> file = s => s.Replace("\\", "\\\\");
        return "[Desktop Entry]\nType=Application\nName=" + file(g.Name) + "\nExec=" + file(Quote(run)) + "\nPath=" + file(run.Substring(0, run.LastIndexOf('/'))) + "\nIcon=applications-games\nTerminal=false\nCategories=Game;\n";
    }

    // Writes all this anew and tells how it gets into the container.
    public static List<string> Make(IList<Game> games)
    {
        var icons = Path.Combine(Place, "games"); Directory.CreateDirectory(icons); foreach (var old in Directory.GetFiles(icons)) File.Delete(old); for (int i = 0; i < games.Count; i++) Write(Path.Combine(icons, "game" + (i + 1) + ".desktop"), Shortcut(games[i], i + 1), true);
        Write(Path.Combine(Place, "first.sh"), First, true); Write(Path.Combine(Place, "start.sh"), Start, true); Write(Path.Combine(Place, "panel.xml"), Panel, false); Write(Path.Combine(Place, "back.xml"), Back, false); const string conf = "/opt/gow/xfce4/xfconf/xfce-perchannel-xml/";
        return new[] { icons + ":" + Inside, Path.Combine(Place, "first.sh") + ":/etc/cont-init.d/90-second-seat.sh", Path.Combine(Place, "start.sh") + ":/opt/gow/launch-comp.sh", Path.Combine(Place, "panel.xml") + ":" + conf + "xfce4-panel.xml", Path.Combine(Place, "back.xml") + ":" + conf + "xfce4-desktop.xml" }.Select(m => m + ":ro").ToList();
    }

    static void Write(string to, string text, bool run) { File.WriteAllText(to, text.Replace("\r", "")); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, (UnixFileMode)Convert.ToInt32(run ? "755" : "644", 8)); }
}
