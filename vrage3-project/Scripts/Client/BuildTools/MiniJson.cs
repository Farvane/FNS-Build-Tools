// FNS Build Tools (vanilla mod): a small JSON reader and writer for settings.json. The reader is the one in FNS Paint
// Gun Color Picker (PickerSettings.cs); System.Text.Json is not allowed in mod scripts by Keen's SDK Builder.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Farvane.BuildTools.Mod;

/// <summary>Parses JSON into Dictionary (case-insensitive keys), List, string, double, bool and null.</summary>
internal static class MiniJson
{
    private const int MaxDepth = 32;

    public static object? Parse(string text)
    {
        int i = 0;
        object? value = Value(text, ref i, 0);
        SkipSpace(text, ref i);
        if (i != text.Length)
            throw Error(text, i, "unexpected text after the settings object");

        return value;
    }

    /// <summary>The member <paramref name="name"/> of <paramref name="obj"/>, or null.</summary>
    public static object? Member(Dictionary<string, object?> obj, string name) =>
        obj.TryGetValue(name, out object? value) ? value : null;

    public static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2);
        quoted.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"': quoted.Append("\\\""); break;
                case '\\': quoted.Append("\\\\"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                default:
                    if (c < ' ')
                        quoted.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        quoted.Append(c);
                    break;
            }
        }

        return quoted.Append('"').ToString();
    }

    private static object? Value(string s, ref int i, int depth)
    {
        if (depth > MaxDepth)
            throw Error(s, i, "nested too deeply");

        SkipSpace(s, ref i);
        if (i >= s.Length)
            throw Error(s, i, "unexpected end of file");

        char c = s[i];
        if (c == '{')
            return Object(s, ref i, depth);

        if (c == '[')
            return Array(s, ref i, depth);

        if (c == '"')
            return String(s, ref i);

        if (Word(s, ref i, "true"))
            return true;

        if (Word(s, ref i, "false"))
            return false;

        if (Word(s, ref i, "null"))
            return null;

        return Number(s, ref i);
    }

    private static Dictionary<string, object?> Object(string s, ref int i, int depth)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        i++;
        SkipSpace(s, ref i);
        if (i < s.Length && s[i] == '}')
        {
            i++;
            return result;
        }

        while (true)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length || s[i] != '"')
                throw Error(s, i, "expected a property name");

            string key = String(s, ref i);
            SkipSpace(s, ref i);
            Expect(s, ref i, ':');
            result[key] = Value(s, ref i, depth + 1);
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ',')
            {
                i++;
                continue;
            }

            Expect(s, ref i, '}');
            return result;
        }
    }

    private static List<object?> Array(string s, ref int i, int depth)
    {
        var result = new List<object?>();
        i++;
        SkipSpace(s, ref i);
        if (i < s.Length && s[i] == ']')
        {
            i++;
            return result;
        }

        while (true)
        {
            result.Add(Value(s, ref i, depth + 1));
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ',')
            {
                i++;
                continue;
            }

            Expect(s, ref i, ']');
            return result;
        }
    }

    private static string String(string s, ref int i)
    {
        var text = new StringBuilder();
        i++;
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"')
                return text.ToString();

            if (c != '\\')
            {
                text.Append(c);
                continue;
            }

            if (i >= s.Length)
                break;

            char e = s[i++];
            switch (e)
            {
                case '"': text.Append('"'); break;
                case '\\': text.Append('\\'); break;
                case '/': text.Append('/'); break;
                case 'b': text.Append('\b'); break;
                case 'f': text.Append('\f'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case 'u':
                    if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                        throw Error(s, i, "bad \\u escape");

                    text.Append((char)code);
                    i += 4;
                    break;
                default:
                    throw Error(s, i, "bad escape");
            }
        }

        throw Error(s, i, "unterminated string");
    }

    private static double Number(string s, ref int i)
    {
        int start = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
            i++;

        if (i == start || !double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw Error(s, start, "unexpected character");

        return value;
    }

    private static bool Word(string s, ref int i, string word)
    {
        if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0)
            return false;

        i += word.Length;
        return true;
    }

    private static void Expect(string s, ref int i, char c)
    {
        if (i >= s.Length || s[i] != c)
            throw Error(s, i, "expected '" + c + "'");

        i++;
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i]))
            i++;
    }

    private static FormatException Error(string s, int i, string what)
    {
        int line = 1;
        for (int k = 0; k < i && k < s.Length; k++)
            if (s[k] == '\n')
                line++;

        return new FormatException("settings.json line " + line + ": " + what);
    }
}

/// <summary>Writes indented JSON objects (2 spaces) member by member.</summary>
internal sealed class MiniJsonWriter
{
    private readonly StringBuilder _text = new StringBuilder();
    private readonly List<bool> _first = new List<bool>();
    private string? _pendingName;

    public override string ToString() => _text.ToString();

    /// <summary>Starts an object: the root, or the value of the member named by <see cref="Name"/>.</summary>
    public void Begin()
    {
        Prefix();
        _text.Append('{');
        _first.Add(true);
    }

    public void End()
    {
        bool empty = _first[_first.Count - 1];
        _first.RemoveAt(_first.Count - 1);
        if (!empty)
            Line();

        _text.Append('}');
    }

    /// <summary>Names the next value (an object started with <see cref="Begin"/>).</summary>
    public void Name(string name) => _pendingName = name;

    public void String(string name, string? value)
    {
        _pendingName = name;
        Prefix();
        _text.Append(value == null ? "null" : MiniJson.Quote(value));
    }

    public void Bool(string name, bool value)
    {
        _pendingName = name;
        Prefix();
        _text.Append(value ? "true" : "false");
    }

    public void Number(string name, double value)
    {
        _pendingName = name;
        Prefix();
        _text.Append(double.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : "0");
    }

    /// <summary>A float, written with its shortest round-trip text (0.3137255, not 0.31372550129890442).</summary>
    public void Number(string name, float value)
    {
        _pendingName = name;
        Prefix();
        _text.Append(float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : "0");
    }

    /// <summary>A member whose value is already JSON text (an array of numbers, say).</summary>
    public void Raw(string name, string json)
    {
        _pendingName = name;
        Prefix();
        _text.Append(json);
    }

    private void Prefix()
    {
        if (_first.Count == 0)
            return;

        int top = _first.Count - 1;
        if (!_first[top])
            _text.Append(',');

        _first[top] = false;
        Line();
        if (_pendingName != null)
        {
            _text.Append(MiniJson.Quote(_pendingName)).Append(": ");
            _pendingName = null;
        }
    }

    private void Line()
    {
        _text.Append(Environment.NewLine);
        _text.Append(' ', 2 * _first.Count);
    }
}
