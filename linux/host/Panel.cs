using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

// The owner's control panel, a page in the browser.
class Panel : Web
{
    readonly Host h; readonly Action menu; public readonly string Version; string news = ""; List<string[]> ids = new List<string[]>(); long asked = -100000;
    public Panel(Host h, Action menu, string version) : base("panel.html") { this.h = h; this.menu = menu; Version = version; Begin(); }

    // While the place is open the program stays, whether somebody looks at it or not.
    public bool Left { get { return h.Idle && Unseen; } }

    static readonly string[] Labels = { "Вход для друга", "Отправьте ему ID той сети, где вы оба, и пароль.", "Пароль для друга", "Скопировать всё", "Новый пароль", "Сейчас", "Здесь появится друг и его игра.", "Процессор", "Память", "Закрыть игру", "Отключить", "Игры для друга", "Он увидит только их. Остальное на вашем ПК для него закрыто.", "Пока пусто. Добавьте хотя бы одну игру, и место можно будет открыть.", "Добавить игру", "Что увидит друг", "Рабочий стол с моими играми", "Свой Steam", "Друг войдёт в свой аккаунт, а его игры скачаются на ваш диск. Защита вашего ПК в этом режиме слабее: Steam требует больше прав. Включайте его только для тех, кому доверяете.",
        "Чтобы он не мешал вам", "Сколько процессора может занять его игра", "Картинка у друга", "Искать короткую дорогу к другу", "Напрямую, без крюка через VPN. Вы с другом узнаете адреса интернета друг друга.", "Добавить в меню приложений", "Закрыть программу", "Программа закрыта, вкладку можно закрыть.", "Скопировано", "Копировать", "Убрать", "Файл, который запускает игру", "Отмена", "Название игры", "Папка всей игры", "В ней должна быть вся игра и ничего лишнего. Если игра хранит там ваш вход или сохранения, друг их увидит. Менять он будет только свою копию.", "Добавить", "Сменить пароль?", "Старый пароль перестанет действовать, а друг будет отключён", "Сменить", "Вкладку можно закрыть, место останется открытым. Чтобы вернуться сюда, запустите программу ещё раз.", "Здесь нет программ для Linux.", "Назад", "Буфер занят" };

    protected override void State(Utf8JsonWriter j, bool first)
    {
        var s = h.S; var phase = h.Phase; bool open = phase == "open", idle = h.Idle, here = open && h.Guest != "", plays = open && h.Visits > 0; var how = h.How; if (Environment.TickCount64 - asked > 3000) { ids = Net.Addresses().Select(a => new[] { a.Key, SeatId.Of(a.Value) }).ToList(); asked = Environment.TickCount64; }
        Action<string, string> say = (n, t) => j.WriteString(n, Lang.T(t)); Action<string, bool> yes = (n, v) => j.WriteBoolean(n, v);
        j.WriteString("lang", Lang.Now); j.WriteString("version", Version); say("state", phase == "failed" ? "Не получилось открыть" : phase == "opening" ? "Открываю" : phase == "closing" ? "Закрываю" : !open ? "Закрыто" : h.Paused ? "Игра друга на паузе" : here ? "Друг здесь" : "Открыто, жду друга"); j.WriteString("dot", phase == "failed" ? "bad" : phase == "opening" || phase == "closing" || h.Paused ? "wait" : open ? "good" : "");
        bool nothing = s.Kind == "desktop" && s.Games.Count == 0; say("about", phase == "opening" || phase == "failed" ? h.Text : phase == "closing" ? "Возвращаю всё, как было" : open ? here ? "" : "Отправьте ему ID и пароль" : nothing ? "Добавьте игру, и можно открывать" : "Подключиться сейчас нельзя"); say("go", phase == "opening" ? "Отмена" : !idle ? "Закрыть" : phase == "failed" ? "Попробовать снова" : "Открыть для друга"); yes("can", phase != "closing" && (!idle || !nothing)); yes("idle", idle); yes("open", open);
        j.WriteString("warning", string.Join("\n", new[] { h.Warning, Volatile.Read(ref news) }.Where(x => x != "").Select(Lang.T))); j.WriteStartArray("ids"); foreach (var i in ids) { j.WriteStartArray(); j.WriteStringValue(Lang.T(i[0])); j.WriteStringValue(i[1]); j.WriteEndArray(); } j.WriteEndArray(); j.WriteString("password", s.Password);
        yes("here", here); yes("plays", plays); say("guest", !here ? "Друг отключился, игра ещё открыта" : how == null || string.IsNullOrEmpty(how.Way) ? "Подключён с адреса " + h.Guest : char.ToUpper(how.Way[0]) + how.Way.Substring(1) + ": задержка " + how.Ping + " мс, потери " + how.Lost + "%" + (how.Kbps > 0 ? ", картинка " + (how.Kbps / 1000.0).ToString("0.#") + " Мбит/с" : "")); j.WriteNumber("cpu", h.Cpu); say("memory", (h.Memory / 1024.0).ToString("0.0") + " ГБ"); say("pause", h.Paused ? "Продолжить" : "Пауза");
        j.WriteStartArray("games"); foreach (var g in s.Games.ToArray()) { j.WriteStartObject(); j.WriteString("name", g.Name); j.WriteString("folder", g.Folder); j.WriteString("wrong", Lang.T(s.Objection(g) ?? "")); j.WriteEndObject(); } j.WriteEndArray();
        j.WriteString("kind", s.Kind); yes("direct", s.Direct); var threads = Environment.ProcessorCount; var part = Wolf.Threads(s.Cpu, threads); say("share", part == "" ? "Без ограничения: тяжёлая игра друга может замедлить вашу." : "Другу " + (threads - int.Parse(part.Split('-')[0])) + " из " + threads + " потоков, остальные всегда ваши."); say("picture", idle ? "Это самое большее. Если интернет у друга слабее, программа сама уменьшит картинку." : "Картинку можно менять, когда место закрыто.");
        j.WriteStartObject("picks"); Pick(j, "cpu", Settings.Shares, s.Cpu, v => v == 100 ? "Весь" : v + "%"); j.WriteStartArray("size"); foreach (var z in Settings.Sizes) Option(j, z, z.Split('x')[1] + "p", z == s.Size); j.WriteEndArray(); Pick(j, "fps", Settings.Rates, s.Fps, v => v + " к/с"); Pick(j, "mbps", Settings.Speeds, s.Mbps, v => v + " Мбит/с"); j.WriteEndObject(); j.WriteStartArray("labels"); foreach (var l in Labels) j.WriteStringValue(Lang.T(l)); j.WriteEndArray();
    }

    static void Option(Utf8JsonWriter j, string value, string text, bool chosen) { j.WriteStartArray(); j.WriteStringValue(value); j.WriteStringValue(Lang.T(text)); j.WriteBooleanValue(chosen); j.WriteEndArray(); }
    static void Pick(Utf8JsonWriter j, string name, int[] of, int now, Func<int, string> text) { j.WriteStartArray(name); foreach (var v in of) Option(j, v.ToString(), text(v), v == now); j.WriteEndArray(); }

    static void Later(Action what) { new Thread(() => { try { what(); } catch (Exception e) when (e is Trouble || e is IOException || e is UnauthorizedAccessException) { Host.Note(e.Message); } }) { IsBackground = true }.Start(); }
    static byte[] Answer(Action<Utf8JsonWriter> what) { using (var to = new MemoryStream()) { using (var j = new Utf8JsonWriter(to)) { j.WriteStartObject(); what(j); j.WriteEndObject(); } return to.ToArray(); } }

    protected override byte[] Press(string what, Func<string, string> get)
    {
        if (what != "/browse") Volatile.Write(ref news, ""); switch (what)
        {
            case "/open": Later(h.Open); break;
            case "/close": Later(h.Close); break;
            case "/end": Later(h.EndGame); break;
            case "/pause": Later(h.Pause); break;
            case "/fresh": Later(h.Fresh); break;
            case "/set": Set(get("what"), get("value")); break;
            case "/drop": h.Change(s => s.Games.RemoveAll(g => g.Name == get("name"))); break;
            case "/add": var no = Add(h, get("name"), get("folder"), get("run")); return Answer(j => j.WriteString("wrong", Lang.T(no ?? "")));
            case "/browse": return Browse(get("at"));
            case "/language": Lang.Choose(get("to")); break;
            case "/menu": menu(); break;
            case "/quit": Closed.Set(); break;
            default: return null;
        }
        return Done;
    }

    // null: added
    public static string Add(Host h, string name, string folder, string run)
    {
        if (!Path.IsPathRooted(folder) || !Path.IsPathRooted(run)) return "Нет папки " + folder; try { var g = new Game { Name = name.Trim(), Folder = Settings.Real(folder), Run = Settings.Real(run) }; string no = null; if (!h.Change(s => { no = s.Objection(g); if (no == null) s.Games.Add(g); })) return "Игры можно менять, когда место закрыто."; return no; }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return "Не сохранилось: " + e.Message; }
    }

    void Set(string what, string value)
    {
        int n; int.TryParse(value, out n); try { h.Change(s => { if (what == "size" && Settings.Sizes.Contains(value)) s.Size = value; else if (what == "kind") s.Kind = value == "steam" ? "steam" : "desktop"; else if (what == "direct") s.Direct = value == "1"; else if (what == "cpu" && Settings.Shares.Contains(n)) s.Cpu = n; else if (what == "fps" && Settings.Rates.Contains(n)) s.Fps = n; else if (what == "mbps" && Settings.Speeds.Contains(n)) s.Mbps = n; }); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Volatile.Write(ref news, "Не сохранилось: " + e.Message); }
    }

    // A browser does not tell a page where a chosen file lies, so the page shows the folders itself: those of the owner, to the owner.
    static byte[] Browse(string at)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); if (at == "" || !Path.IsPathRooted(at) || !Directory.Exists(at)) at = home; at = Path.TrimEndingDirectorySeparator(Path.GetFullPath(at)); var folders = new List<string>(); var files = new List<string>(); var each = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        try { folders = Directory.EnumerateDirectories(at, "*", each).Take(2000).Select(Path.GetFileName).OrderBy(n => n.StartsWith('.')).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(); files = Directory.EnumerateFiles(at, "*", each).Take(5000).Where(Program1).Take(500).Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Answer(j => { j.WriteString("at", at); j.WriteString("up", Path.GetDirectoryName(at) ?? ""); j.WriteStartArray("folders"); foreach (var f in folders) j.WriteStringValue(f); j.WriteEndArray(); j.WriteStartArray("files"); foreach (var f in files) j.WriteStringValue(f); j.WriteEndArray(); });
    }

    static readonly string[] Not = { ".so", ".dll", ".exe", ".txt", ".png", ".jpg", ".pdf", ".dat", ".pak", ".html" };
    static bool Program1(string file) { try { return Settings.Starts(file) && !Not.Contains(Path.GetExtension(file).ToLowerInvariant()) && !Path.GetFileName(file).Contains(".so."); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } }
}
