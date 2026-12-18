using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MoreRolesPlus.Commands;

// 名前とチャットに書けるタグ (色・太字・斜体・下線・取り消し線) を整える。
// 許すのは見た目を飾るタグだけ。大きさ・位置・行・透明・絵・フォントのタグは、名前を消す・ほかの表示を崩す・
// 他人やお知らせになりすますのに使えるので捨てる。色は不透明に直し、開いたままのタグは最後に閉じる
// (名前の後ろに役職などの字が続いても染まらないように)。閉じる相手のいない閉じタグも捨てる
internal static class RichText
{
    public const int MaxNameRaw = 120; // タグ込みの名前の長さの上限 (名前はホストが全員へ配るので抑える)
    private const int MaxTags = 16;
    private const int MaxDepth = 8;

    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["red"] = "FF0000", ["green"] = "00FF00", ["blue"] = "0000FF", ["yellow"] = "FFFF00",
        ["orange"] = "FF8000", ["purple"] = "A020F0", ["black"] = "000000", ["white"] = "FFFFFF",
    };

    // 名前: タグを整え、制御文字・書式文字 (改行・ゼロ幅・向きの切り替えなど) と裸の < > を除く
    public static string Name(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s ?? "")
            if (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format) sb.Append(c);
        return Clean(sb.ToString().Trim(), name: true);
    }

    // チャット: タグを整える。見える字に [ がある文はタグを全部外す
    // (耳打ちや仲間のチャットの見出しは [ で始まる色付きの字なので、色を付けて偽の見出しを作れないように)
    public static string Chat(string s)
    {
        string t = Clean(s, name: false);
        string v = Visible(t);
        return v.IndexOf('[') >= 0 ? v : t;
    }

    // 耳打ちなどの本文 (見出しは別に付くので [ の決まりは要らない)
    public static string Body(string s) => Clean(s, name: false);

    // 許すタグが 1 つでもあるか (無ければ本編の送信のままでよい)
    public static bool HasTag(string s)
    {
        if (string.IsNullOrEmpty(s) || s.IndexOf('<') < 0) return false;
        string t = Clean(s, name: false);
        return t.Length != Visible(t).Length;
    }

    // 見える字だけ (長さ・同じ名前・禁止語の判定に使う)。整えた後の文に使う (整える前の文では、外したタグの前後が繋がって組み上がることがある)
    public static string Visible(string s)
    {
        if (string.IsNullOrEmpty(s) || s.IndexOf('<') < 0) return s ?? "";
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '<' && TagEnd(s, i) is int end and >= 0) { i = end; continue; }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    // i の < に対応する > の位置。次の < より前に > が無ければ -1 (タグでない裸の <)
    private static int TagEnd(string s, int i)
    {
        for (int j = i + 1; j < s.Length; j++)
        {
            if (s[j] == '>') return j;
            if (s[j] == '<') return -1;
        }
        return -1;
    }

    private static string Clean(string s, bool name)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 16);
        var open = new List<string>(); // 開いているタグ ("b" / "color" など)
        int tags = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '>') { if (!name) sb.Append(c); continue; }
            if (c != '<') { sb.Append(c); continue; }
            int end = TagEnd(s, i);
            // タグにならない裸の < (「<3」など) はチャットでは本編と同じく残す。名前は後ろに字が続くので除く。
            // 後ろに > がある時は全角にする (間の許さないタグを外すと < と > が繋がって、外したタグが組み上がるので)
            if (end < 0) { if (!name) sb.Append(s.IndexOf('>', i + 1) >= 0 ? '＜' : c); continue; }
            string body = s.Substring(i + 1, end - i - 1).Trim();
            i = end;
            if (tags >= MaxTags) continue;
            if (body.StartsWith('/'))
            {
                string key = CloseKey(body[1..].Trim());
                int at = key == null ? -1 : open.LastIndexOf(key);
                if (at < 0) continue;
                for (int k = open.Count - 1; k >= at; k--) sb.Append("</").Append(open[k]).Append('>');
                open.RemoveRange(at, open.Count - at);
                tags++;
                continue;
            }
            if (open.Count >= MaxDepth) continue;
            string tag = OpenTag(body, out string opened);
            if (tag == null) continue;
            sb.Append(tag);
            open.Add(opened);
            tags++;
        }
        for (int k = open.Count - 1; k >= 0; k--) sb.Append("</").Append(open[k]).Append('>');
        return sb.ToString();
    }

    private static string CloseKey(string body)
    {
        string b = body.ToLowerInvariant();
        return b is "b" or "i" or "u" or "s" or "color" ? b : null;
    }

    // 許すタグなら整えた形を返す (opened = 閉じる時の名前)。許さないタグは null
    private static string OpenTag(string body, out string opened)
    {
        opened = null;
        string b = body.ToLowerInvariant();
        if (b is "b" or "i" or "u" or "s") { opened = b; return $"<{b}>"; }
        string value = null;
        if (b.StartsWith('#')) value = b;
        else if (b.StartsWith("color="))
        {
            value = body[6..].Trim().Trim('"', '\'');
        }
        if (value == null || !TryColor(value, out string hex)) return null;
        opened = "color";
        return $"<#{hex}>";
    }

    // 色を #RRGGBB に直す (透明度は捨てて不透明にする)
    private static bool TryColor(string v, out string hex)
    {
        hex = null;
        if (Named.TryGetValue(v, out var n)) { hex = n; return true; }
        if (v.Length < 2 || v[0] != '#') return false;
        string h = v[1..];
        foreach (char c in h)
            if (!Uri.IsHexDigit(c)) return false;
        switch (h.Length)
        {
            case 3: case 4: hex = $"{h[0]}{h[0]}{h[1]}{h[1]}{h[2]}{h[2]}"; break;
            case 6: case 8: hex = h[..6]; break;
            default: return false;
        }
        hex = hex.ToUpperInvariant();
        return true;
    }
}
