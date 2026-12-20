namespace TermLink.Core.Sessions;

/// <summary>
/// OpenSSH ssh_config 解析器（仅提取连接所需字段）。
/// 支持 Host 多模式、HostName、Port、User、IdentityFile、ProxyJump、ProxyCommand、
/// ServerAliveInterval、Compression；忽略 Match 块与 Include。同一块内先出现的值优先。
/// </summary>
public static class SshConfigParser
{
    public sealed class Entry
    {
        public string Alias { get; set; } = "";
        public string HostName { get; set; } = "";
        public int? Port { get; set; }
        public string? User { get; set; }
        public string? IdentityFile { get; set; }
        public string? ProxyJump { get; set; }
        public string? ProxyCommand { get; set; }
        public int? ServerAliveInterval { get; set; }
        public bool? Compression { get; set; }
    }

    public static List<Entry> Parse(string content)
    {
        var result = new List<Entry>();
        var current = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool skipBlock = false;
        bool hasHostBlock = false;

        foreach (string rawLine in (content ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;

            List<string> tokens = Tokenize(line);
            if (tokens.Count < 2)
                continue;

            string key = tokens[0].ToLowerInvariant();
            if (key == "host")
            {
                current = new List<Entry>();
                seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                hasHostBlock = true;
                skipBlock = false;
                foreach (string pattern in tokens.Skip(1))
                {
                    if (pattern.Length == 0 || pattern.IndexOfAny(['*', '?', '!']) >= 0)
                    {
                        skipBlock = true;
                        break;
                    }
                }
                if (!skipBlock)
                {
                    foreach (string alias in tokens.Skip(1))
                    {
                        var entry = new Entry { Alias = alias };
                        current.Add(entry);
                        result.Add(entry);
                    }
                }
                continue;
            }

            if (key == "match")
            {
                current = new List<Entry>();
                skipBlock = true;
                continue;
            }

            if (skipBlock || !hasHostBlock || current.Count == 0)
                continue;
            if (!seen.Add(key))
                continue;

            string value = string.Join(' ', tokens.Skip(1));
            foreach (Entry entry in current)
            {
                switch (key)
                {
                    case "hostname":
                        entry.HostName = value;
                        break;
                    case "port":
                        if (int.TryParse(value, out int port) && port is > 0 and <= 65535)
                            entry.Port = port;
                        break;
                    case "user":
                        entry.User = value;
                        break;
                    case "identityfile":
                        entry.IdentityFile = value;
                        break;
                    case "proxyjump":
                        entry.ProxyJump = value.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : value;
                        break;
                    case "proxycommand":
                        entry.ProxyCommand = value.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : value;
                        break;
                    case "serveraliveinterval":
                        if (int.TryParse(value, out int interval) && interval >= 0)
                            entry.ServerAliveInterval = interval;
                        break;
                    case "compression":
                        entry.Compression = value.Equals("yes", StringComparison.OrdinalIgnoreCase)
                            || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                }
            }
        }

        return result;
    }

    private static string StripComment(string line)
    {
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '#' && !inSingle && !inDouble)
                return line[..i];
        }
        return line;
    }

    private static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool inSingle = false, inDouble = false;
        bool hasToken = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                hasToken = true;
                continue;
            }
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                hasToken = true;
                continue;
            }
            if (!inSingle && !inDouble && (c == ' ' || c == '\t'))
            {
                if (hasToken)
                {
                    tokens.Add(sb.ToString());
                    sb.Clear();
                    hasToken = false;
                }
                continue;
            }
            // OpenSSH 允许 Key=Value 写法（含等号两侧的空格）
            if (!inSingle && !inDouble && c == '=' && tokens.Count <= 1)
            {
                if (sb.Length > 0)
                {
                    tokens.Add(sb.ToString());
                    sb.Clear();
                }
                hasToken = false;
                continue;
            }
            sb.Append(c);
            hasToken = true;
        }
        if (hasToken)
            tokens.Add(sb.ToString());
        return tokens;
    }
}
