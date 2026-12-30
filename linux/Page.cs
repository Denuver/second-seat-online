using System;
using System.IO;
using System.Text.Json;
using System.Threading;

// The page of the friend's program.
class Page : Web
{
    readonly Connect c; readonly Action menu; readonly object asking = new object(); string[] question; int answer; readonly ManualResetEventSlim answered = new ManualResetEventSlim(); int number;
    public Page(Connect c, Action menu) : base("page.html") { this.c = c; this.menu = menu; c.Asks = Ask; Begin(); }
    public bool Left { get { return !c.Busy && Unseen; } }

    int Ask(string title, string body, string first, string second) { lock (asking) { answered.Reset(); answer = 0; question = new[] { title, body, first, second, (++number).ToString() }; } answered.Wait(TimeSpan.FromMinutes(5)); lock (asking) { question = null; return answer; } }

    static readonly string[] Labels = { "Подключиться к игре", "ID и пароль даст друг, у которого стоит игра. Можно вставить сразу всё его сообщение.", "Пароль", "Играть", "Хозяин ПК может видеть экран с игрой. Ваш собственный компьютер ему не виден.", "Добавить в меню приложений", "Закрыть программу", "Программа закрыта, вкладку можно закрыть." };

    protected override void State(Utf8JsonWriter j, bool first)
    {
        j.WriteString("lang", Lang.Now); j.WriteString("said", Lang.T(c.Last1)); j.WriteBoolean("bad", c.Wrong); j.WriteBoolean("busy", c.Busy); j.WriteNumber("percent", c.Percent); j.WriteString("road", Lang.T(c.RoadText ?? "")); j.WriteString("newer", Lang.T(c.Newer)); j.WriteString("version", Connect.Mine.ToString(3));
        string[] q; lock (asking) q = question; if (q != null) { j.WriteStartObject("ask"); j.WriteString("title", Lang.T(q[0])); j.WriteString("body", Lang.T(q[1])); j.WriteString("first", Lang.T(q[2])); j.WriteString("second", Lang.T(q[3])); j.WriteString("number", q[4]); j.WriteEndObject(); }
        j.WriteStartArray("labels"); foreach (var l in Labels) j.WriteStringValue(Lang.T(l)); j.WriteEndArray(); if (first) j.WriteString("id", Connect.Remember);
    }

    protected override byte[] Press(string what, Func<string, string> get)
    {
        switch (what)
        {
            case "/play": new Thread(() => c.Play(get("id"), get("password"))) { IsBackground = true }.Start(); break;
            case "/language": Lang.Choose(get("to")); break;
            case "/road": new Thread(() => c.Decide(true)) { IsBackground = true }.Start(); break;
            case "/answer": lock (asking) if (question != null && question[4] == get("number")) { answer = get("say") == "1" ? 1 : 2; answered.Set(); } break;
            case "/paste": var two = Connect.Message(get("text")); if (two != null) using (var to = new MemoryStream()) { using (var j = new Utf8JsonWriter(to)) { j.WriteStartObject(); j.WriteString("id", two[0]); j.WriteString("password", two[1]); j.WriteEndObject(); } c.Pasted(get("text")); return to.ToArray(); } break;
            case "/menu": menu(); break;
            case "/quit": Closed.Set(); break;
            default: return null;
        }
        return Done;
    }
}
