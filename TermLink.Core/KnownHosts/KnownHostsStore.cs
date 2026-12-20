using System.Security.Cryptography;

namespace TermLink.Core.KnownHosts;

public sealed class KnownHost
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string KeyType { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string? PublicKey { get; set; }
    public string FirstSeenAt { get; set; } = "";
    public string LastSeenAt { get; set; } = "";
}

public sealed class KnownHostsDocument
{
    public int Version { get; set; } = 1;
    public List<KnownHost> Hosts { get; set; } = new();
}

public enum HostKeyVerdict
{
    /// <summary>没有记录，需要用户首次确认。</summary>
    Unknown,
    /// <summary>已信任且指纹一致。</summary>
    Trusted,
    /// <summary>主机有记录但指纹不一致，默认阻断。</summary>
    Changed,
}

public sealed record HostKeyCheckResult(HostKeyVerdict Verdict, KnownHost? Existing);

/// <summary>known_hosts.json 存储；支持 OpenSSH known_hosts 导入。</summary>
public sealed class KnownHostsStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private KnownHostsDocument _doc;

    public KnownHostsStore(string? path = null)
    {
        _path = path ?? AppPaths.KnownHostsFile;
        _doc = LoadCore();
    }

    public static string ComputeFingerprint(byte[] publicKey)
    {
        byte[] hash = SHA256.HashData(publicKey);
        return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
    }

    public List<KnownHost> List()
    {
        lock (_gate)
            return _doc.Hosts.Select(Clone).ToList();
    }

    public HostKeyCheckResult Check(string host, int port, string keyType, string fingerprint)
    {
        lock (_gate)
        {
            KnownHost? existing = FindCore(host, port, keyType);
            if (existing is null)
                return new HostKeyCheckResult(HostKeyVerdict.Unknown, null);
            return string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal)
                ? new HostKeyCheckResult(HostKeyVerdict.Trusted, Clone(existing))
                : new HostKeyCheckResult(HostKeyVerdict.Changed, Clone(existing));
        }
    }

    public KnownHost Trust(string host, int port, string keyType, string fingerprint, string? publicKey = null)
    {
        lock (_gate)
        {
            string now = DateTimeOffset.UtcNow.ToString("O");
            KnownHost? existing = FindCore(host, port, keyType);
            if (existing is null)
            {
                existing = new KnownHost
                {
                    Host = host,
                    Port = port,
                    KeyType = keyType,
                    Fingerprint = fingerprint,
                    PublicKey = publicKey,
                    FirstSeenAt = now,
                    LastSeenAt = now,
                };
                _doc.Hosts.Add(existing);
            }
            else
            {
                existing.Fingerprint = fingerprint;
                existing.PublicKey = publicKey;
                existing.LastSeenAt = now;
            }
            Persist();
            return Clone(existing);
        }
    }

    public bool Remove(string host, int port, string? keyType = null)
    {
        lock (_gate)
        {
            int removed = _doc.Hosts.RemoveAll(h =>
                string.Equals(h.Host, host, StringComparison.OrdinalIgnoreCase)
                && h.Port == port
                && (keyType is null || string.Equals(h.KeyType, keyType, StringComparison.Ordinal)));
            if (removed == 0)
                return false;
            Persist();
            return true;
        }
    }

    /// <summary>导入 OpenSSH known_hosts 文本，返回新增/更新条数。</summary>
    public int ImportOpenSsh(string content)
    {
        int count = 0;
        var lines = (content ?? "").Replace("\r\n", "\n").Split('\n');
        lock (_gate)
        {
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('@'))
                    continue;
                string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3)
                    continue;
                string hostField = parts[0];
                string keyType = parts[1];
                string keyBase64 = parts[2];
                byte[] keyBytes;
                try
                {
                    keyBytes = Convert.FromBase64String(keyBase64);
                }
                catch (FormatException)
                {
                    continue;
                }
                string fingerprint = ComputeFingerprint(keyBytes);
                foreach (string entry in hostField.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    (string host, int port) = ParseHostField(entry);
                    if (host.Length == 0)
                        continue;
                    KnownHost? existing = FindCore(host, port, keyType);
                    string now = DateTimeOffset.UtcNow.ToString("O");
                    if (existing is null)
                    {
                        _doc.Hosts.Add(new KnownHost
                        {
                            Host = host,
                            Port = port,
                            KeyType = keyType,
                            Fingerprint = fingerprint,
                            PublicKey = keyBase64,
                            FirstSeenAt = now,
                            LastSeenAt = now,
                        });
                    }
                    else
                    {
                        existing.Fingerprint = fingerprint;
                        existing.PublicKey = keyBase64;
                        existing.LastSeenAt = now;
                    }
                    count++;
                }
            }
            if (count > 0)
                Persist();
        }
        return count;
    }

    private static (string Host, int Port) ParseHostField(string entry)
    {
        string value = entry.Trim();
        // OpenSSH 非 22 端口写作 [host]:port
        if (value.StartsWith('['))
        {
            int close = value.IndexOf(']');
            if (close > 1 && close + 1 < value.Length && value[close + 1] == ':')
            {
                string h = value[1..close];
                if (int.TryParse(value[(close + 2)..], out int p) && p is > 0 and <= 65535)
                    return (h, p);
                return ("", 22);
            }
            return ("", 22);
        }
        return (value, 22);
    }

    private KnownHost? FindCore(string host, int port, string keyType) =>
        _doc.Hosts.FirstOrDefault(h =>
            string.Equals(h.Host, host, StringComparison.OrdinalIgnoreCase)
            && h.Port == port
            && string.Equals(h.KeyType, keyType, StringComparison.OrdinalIgnoreCase));

    private KnownHostsDocument LoadCore()
    {
        try
        {
            return JsonFile.Read<KnownHostsDocument>(_path) ?? new KnownHostsDocument();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException)
        {
            return new KnownHostsDocument();
        }
    }

    private void Persist() => JsonFile.Write(_path, _doc);

    private static KnownHost Clone(KnownHost h) => new()
    {
        Host = h.Host,
        Port = h.Port,
        KeyType = h.KeyType,
        Fingerprint = h.Fingerprint,
        PublicKey = h.PublicKey,
        FirstSeenAt = h.FirstSeenAt,
        LastSeenAt = h.LastSeenAt,
    };
}
