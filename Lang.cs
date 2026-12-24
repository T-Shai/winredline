// Translations. English is written in the code; other languages are gettext files, lang\<code>.po.
// To add a language: copy lang\fr.po, translate the msgstr lines, name it after the language (de.po, es.po...).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

static class L
{
    static volatile Dictionary<string, string> table = new Dictionary<string, string>();
    static volatile CultureInfo culture = CultureInfo.InvariantCulture;
    static readonly string Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lang");

    public static string Current = "en";
    public static CultureInfo Culture { get { return culture; } }

    public static string T(string english, params object[] args)
    {
        string s;
        if (!table.TryGetValue(english, out s) || s.Length == 0) s = english;
        if (args.Length == 0) return s;
        try { return string.Format(culture, s, args); }
        catch (FormatException) { return string.Format(culture, english, args); } // broken translation
    }

    public static string[] Available()
    {
        List<string> r = new List<string> { "en" };
        if (Directory.Exists(Dir))
            r.AddRange(Directory.GetFiles(Dir, "*.po").Select(f => Path.GetFileNameWithoutExtension(f)).Where(c => c != "en" && Find(c) != null).OrderBy(c => c));
        return r.ToArray();
    }

    static CultureInfo Find(string code)
    {
        try { return CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { return null; }
    }

    public static string NameOf(string code)
    {
        CultureInfo c = Find(code);
        string n = c == null ? code : c.NativeName;
        return char.ToUpper(n[0]) + n.Substring(1);
    }

    public static void Use(string code)
    {
        if (!Available().Contains(code)) code = "en";
        Dictionary<string, string> t = new Dictionary<string, string>();
        try { if (code != "en") t = Read(Path.Combine(Dir, code + ".po")); }
        catch (IOException) { code = "en"; }
        catch (UnauthorizedAccessException) { code = "en"; }
        table = t;
        culture = code == "en" ? CultureInfo.InvariantCulture : Find(code);
        Current = code;
    }

    static Dictionary<string, string> Read(string file)
    {
        Dictionary<string, string> t = new Dictionary<string, string>();
        string id = "", str = "";
        bool inStr = false;
        foreach (string raw in File.ReadAllLines(file, Encoding.UTF8).Concat(new string[] { "msgid \"\"" }))
        {
            string l = raw.Trim();
            if (l.StartsWith("msgid "))
            {
                if (id.Length > 0) t[id] = str;
                id = Unquote(l.Substring(6)); str = ""; inStr = false;
            }
            else if (l.StartsWith("msgstr ")) { str = Unquote(l.Substring(7)); inStr = true; }
            else if (l.StartsWith("\"")) { if (inStr) str += Unquote(l); else id += Unquote(l); }
        }
        return t;
    }

    static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length < 2 || s[0] != '"' || s[s.Length - 1] != '"') return "";
        return s.Substring(1, s.Length - 2).Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\\\", "\\");
    }
}
