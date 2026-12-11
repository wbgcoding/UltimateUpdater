using System.Globalization;
using System.IO;
using System.Text;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Reads a registry backup written by <see cref="RegistryBackupService"/> into key and value records, and keeps
/// ONLY the records <see cref="CleanupRestoreRules"/> allows (strictly below an Uninstall root). Nothing in the
/// file is ever imported as such: the records are what travels to the elevated worker, never the file or its path.
/// Strict by design: a key with one value this parser does not understand is dropped whole, a deletion line
/// (<c>[-key]</c>, <c>"x"=-</c>) never produces anything, and a file that does not start like an export yields null.
/// </summary>
internal static class RegistryRestoreParser
{
    private const string Header = "Windows Registry Editor Version 5.00";

    /// <summary>The most records collected from one file, a guard against a hand-made huge file.</summary>
    private const int MaxCollectedKeys = 20_000;

    internal const long MaxFileBytes = 64L * 1024 * 1024;

    internal sealed record ParseResult(IReadOnlyList<RestoreKeyDto> Keys, int Dropped);

    private sealed class KeyBuilder(string path)
    {
        public string Path { get; } = path;

        public Dictionary<string, RestoreValueDto> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Invalid { get; set; }
    }

    /// <summary>The records of <paramref name="file"/> that may be restored, parents before children; null when
    /// the file is missing, too large or not a registry export.</summary>
    public static ParseResult? ParseFile(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > MaxFileBytes)
                return null;

            return Parse(File.ReadLines(file, Encoding.Unicode));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static ParseResult? Parse(IEnumerable<string> lines)
    {
        var keys = new Dictionary<string, KeyBuilder>(StringComparer.OrdinalIgnoreCase);
        KeyBuilder? current = null;
        StringBuilder? pending = null;
        var first = true;

        foreach (var raw in lines)
        {
            if (first)
            {
                first = false;
                if (!raw.TrimEnd().TrimStart('﻿').Equals(Header, StringComparison.Ordinal))
                    return null;

                continue;
            }

            string line;
            if (pending is not null)
            {
                var piece = raw.Trim();
                if (piece.EndsWith('\\'))
                {
                    pending.Append(piece, 0, piece.Length - 1);
                    if (pending.Length > CleanupRestoreRules.MaxValueBytes * 3 + 256)
                    {
                        pending = null;
                        current = Invalidate(current);
                    }

                    continue;
                }

                pending.Append(piece);
                line = pending.ToString();
                pending = null;
            }
            else
            {
                line = raw.TrimEnd();
                if (line.Length == 0)
                    continue;

                if (!line.StartsWith('[') && line.EndsWith('\\') && line.Contains("=hex", StringComparison.Ordinal))
                {
                    pending = new StringBuilder(line, 0, line.Length - 1, line.Length * 2);
                    continue;
                }
            }

            if (line.StartsWith('['))
            {
                current = line.Length >= 3 && line.EndsWith(']') && line[1] != '-'
                    ? Open(keys, line[1..^1])
                    : null;
                continue;
            }

            if (current is null || current.Invalid)
                continue;

            if (TryParseValue(line, out var value))
            {
                current.Values[value.Name] = value;
            }
            else
            {
                current.Invalid = true;
            }
        }

        if (first)
            return null;

        // A hex continuation still open at the end of the file: the value was cut off, so its key cannot be restored whole.
        if (pending is not null)
            current = Invalidate(current);

        var good = keys.Values.Where(k => !k.Invalid && k.Values.Values.All(v => CleanupRestoreRules.ValueRefusal(v) is null)).ToList();
        var result = good
            .OrderBy(k => CleanupRestoreRules.DepthOf(k.Path))
            .ThenBy(k => k.Path, StringComparer.OrdinalIgnoreCase)
            .Select(k => new RestoreKeyDto { KeyPath = k.Path, Values = [.. k.Values.Values] })
            .ToList();
        return new ParseResult(result, keys.Count - good.Count);
    }

    private static KeyBuilder? Invalidate(KeyBuilder? key)
    {
        if (key is not null)
            key.Invalid = true;

        return key;
    }

    /// <summary>The builder for a key header, or null when the key is not one a restore may touch.</summary>
    private static KeyBuilder? Open(Dictionary<string, KeyBuilder> keys, string header)
    {
        var shortPath = ToShortPath(header);
        if (shortPath is null || CleanupRestoreRules.KeyPathRefusal(shortPath) is not null)
            return null;

        if (keys.TryGetValue(shortPath, out var existing))
            return existing;

        if (keys.Count >= MaxCollectedKeys)
            return null;

        var created = new KeyBuilder(shortPath);
        keys[shortPath] = created;
        return created;
    }

    /// <summary>The short hive form of an export's long hive name; null for any other hive.</summary>
    internal static string? ToShortPath(string header)
    {
        const string Local = @"HKEY_LOCAL_MACHINE\";
        const string User = @"HKEY_CURRENT_USER\";
        if (header.StartsWith(Local, StringComparison.OrdinalIgnoreCase))
            return @"HKLM\" + header[Local.Length..];

        if (header.StartsWith(User, StringComparison.OrdinalIgnoreCase))
            return @"HKCU\" + header[User.Length..];

        return null;
    }

    /// <summary>One value line exactly as <see cref="RegistryBackupService"/> writes it: name (or @), then a quoted
    /// string, dword or hex value. Anything else, including a value deletion, fails.</summary>
    internal static bool TryParseValue(string line, out RestoreValueDto value)
    {
        value = new RestoreValueDto();
        var index = 0;
        string name;
        if (line.StartsWith('@'))
        {
            name = string.Empty;
            index = 1;
        }
        else if (line.StartsWith('"'))
        {
            if (!TryReadQuoted(line, ref index, out name))
                return false;
        }
        else
        {
            return false;
        }

        if (index >= line.Length || line[index] != '=')
            return false;

        var rest = line.AsSpan(index + 1);
        if (rest.Length == 0)
            return false;

        if (rest[0] == '"')
        {
            var at = 0;
            var text = rest.ToString();
            if (!TryReadQuoted(text, ref at, out var unescaped) || at != text.Length)
                return false;

            var bytes = new byte[Encoding.Unicode.GetByteCount(unescaped) + 2];
            Encoding.Unicode.GetBytes(unescaped, bytes);
            value = new RestoreValueDto { Name = name, Type = 1, Data = bytes };
            return true;
        }

        if (rest.StartsWith("dword:", StringComparison.Ordinal))
        {
            var digits = rest[6..];
            if (digits.Length is < 1 or > 8
                || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var dword))
            {
                return false;
            }

            value = new RestoreValueDto { Name = name, Type = 4, Data = BitConverter.GetBytes(dword) };
            return true;
        }

        if (rest.StartsWith("hex", StringComparison.Ordinal))
        {
            uint type = 3;
            var after = rest[3..];
            if (after.StartsWith("(", StringComparison.Ordinal))
            {
                var close = after.IndexOf(')');
                if (close < 2 || close > 9 || close + 1 >= after.Length || after[close + 1] != ':'
                    || !uint.TryParse(after[1..close], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out type))
                {
                    return false;
                }

                after = after[(close + 2)..];
            }
            else if (after.StartsWith(":", StringComparison.Ordinal))
            {
                after = after[1..];
            }
            else
            {
                return false;
            }

            if (!TryReadHex(after, out var data))
                return false;

            value = new RestoreValueDto { Name = name, Type = type, Data = data };
            return true;
        }

        return false;
    }

    /// <summary>A quoted text starting at <paramref name="index"/>; only the two escapes the backup writes
    /// (a backslash and a quote) are accepted. <paramref name="index"/> ends just past the closing quote.</summary>
    private static bool TryReadQuoted(string text, ref int index, out string result)
    {
        result = string.Empty;
        if (index >= text.Length || text[index] != '"')
            return false;

        var sb = new StringBuilder();
        for (var i = index + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                index = i + 1;
                result = sb.ToString();
                return true;
            }

            if (c == '\\')
            {
                if (i + 1 >= text.Length || text[i + 1] is not ('\\' or '"'))
                    return false;

                sb.Append(text[i + 1]);
                i++;
                continue;
            }

            if (char.IsControl(c))
                return false;

            sb.Append(c);
        }

        return false;
    }

    private static bool TryReadHex(ReadOnlySpan<char> text, out byte[] data)
    {
        data = [];
        if (text.Length == 0)
            return true;

        if (text[^1] == ',')
            text = text[..^1];

        var list = new List<byte>();
        foreach (var range in text.Split(','))
        {
            var token = text[range];
            if (token.Length != 2
                || !byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
            {
                return false;
            }

            if (list.Count >= CleanupRestoreRules.MaxValueBytes)
                return false;

            list.Add(b);
        }

        data = [.. list];
        return true;
    }
}
