using System.Text.Json;

namespace TermLink.Core.Sessions;

public sealed class ImportSshConfigResult
{
    public int Imported { get; set; }
    public int Skipped { get; set; }
    public List<Session> Sessions { get; set; } = new();
}

/// <summary>会话与分组存储（sessions.json）。所有写操作原子替换并保留最近备份。</summary>
public sealed class SessionStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _backupDir;
    private SessionsDocument _doc;

    public SessionStore(string? path = null, string? backupDir = null)
    {
        _path = path ?? AppPaths.SessionsFile;
        _backupDir = backupDir ?? AppPaths.BackupsDirectory;
        _doc = LoadCore();
    }

    public SessionsDocument Snapshot()
    {
        lock (_gate)
            return Clone(_doc);
    }

    public Session? Get(string id)
    {
        lock (_gate)
            return _doc.Sessions.FirstOrDefault(s => s.Id == id) is { } s ? Clone(s) : null;
    }

    public Session Save(Session session)
    {
        if (string.IsNullOrWhiteSpace(session.Id))
            session.Id = IdGen.New("sess");
        session.Name = string.IsNullOrWhiteSpace(session.Name)
            ? (string.IsNullOrWhiteSpace(session.Host) ? "未命名会话" : session.Host)
            : session.Name.Trim();
        session.Auth ??= new AuthConfig();
        session.Proxy ??= new ProxyConfig();
        session.JumpHosts ??= new List<string>();
        session.Terminal ??= new TerminalOptions();
        session.KeepAlive ??= new KeepAliveOptions();
        session.Forwarding ??= new List<ForwardRule>();
        session.Options ??= new SessionOptions();
        session.Port = session.Port is > 0 and <= 65535 ? session.Port : 22;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_gate)
        {
            Session stored = Clone(session);
            int index = _doc.Sessions.FindIndex(s => s.Id == stored.Id);
            if (index >= 0)
            {
                stored.CreatedAt = _doc.Sessions[index].CreatedAt == 0 ? now : _doc.Sessions[index].CreatedAt;
                stored.UpdatedAt = now;
                _doc.Sessions[index] = stored;
            }
            else
            {
                stored.CreatedAt = now;
                stored.UpdatedAt = now;
                _doc.Sessions.Add(stored);
            }
            Persist();
            return Clone(stored);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            int removed = _doc.Sessions.RemoveAll(s => s.Id == id);
            if (removed == 0)
                return false;
            Persist();
            return true;
        }
    }

    public Session? Duplicate(string id)
    {
        lock (_gate)
        {
            Session? source = _doc.Sessions.FirstOrDefault(s => s.Id == id);
            if (source is null)
                return null;
            Session copy = Clone(source);
            copy.Id = IdGen.New("sess");
            copy.Name = source.Name + " (副本)";
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            copy.CreatedAt = now;
            copy.UpdatedAt = now;
            _doc.Sessions.Add(copy);
            Persist();
            return Clone(copy);
        }
    }

    public bool MoveSession(string id, string? groupId, int index = -1)
    {
        lock (_gate)
        {
            Session? session = _doc.Sessions.FirstOrDefault(s => s.Id == id);
            if (session is null)
                return false;
            session.GroupId = groupId;
            session.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (index >= 0)
            {
                _doc.Sessions.Remove(session);
                List<Session> siblings = _doc.Sessions.Where(s => s.GroupId == groupId).ToList();
                if (index >= siblings.Count)
                    _doc.Sessions.Add(session);
                else
                    _doc.Sessions.Insert(_doc.Sessions.IndexOf(siblings[Math.Clamp(index, 0, siblings.Count - 1)]), session);
            }
            Persist();
            return true;
        }
    }

    public SessionGroup SaveGroup(SessionGroup group)
    {
        if (string.IsNullOrWhiteSpace(group.Id))
            group.Id = IdGen.New("grp");
        group.Name = string.IsNullOrWhiteSpace(group.Name) ? "新建分组" : group.Name.Trim();
        lock (_gate)
        {
            int index = _doc.Groups.FindIndex(g => g.Id == group.Id);
            if (index >= 0)
                _doc.Groups[index] = group;
            else
                _doc.Groups.Add(group);
            Persist();
            return group;
        }
    }

    /// <summary>删除分组：子分组与其中的会话上移到父级（不删除会话）。</summary>
    public bool DeleteGroup(string id)
    {
        lock (_gate)
        {
            SessionGroup? group = _doc.Groups.FirstOrDefault(g => g.Id == id);
            if (group is null)
                return false;
            foreach (SessionGroup child in _doc.Groups.Where(g => g.ParentId == id))
                child.ParentId = group.ParentId;
            foreach (Session session in _doc.Sessions.Where(s => s.GroupId == id))
                session.GroupId = group.ParentId;
            _doc.Groups.Remove(group);
            Persist();
            return true;
        }
    }

    public ImportSshConfigResult ImportSshConfig(string content)
    {
        var result = new ImportSshConfigResult();
        List<SshConfigParser.Entry> entries = SshConfigParser.Parse(content);
        if (entries.Count == 0)
            return result;

        lock (_gate)
        {
            var byName = _doc.Sessions
                .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var pendingJumps = new List<(Session Session, string ProxyJump)>();
            var imported = new List<Session>();

            foreach (SshConfigParser.Entry entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Alias))
                    continue;
                if (byName.ContainsKey(entry.Alias))
                {
                    result.Skipped++;
                    continue;
                }

                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var session = new Session
                {
                    Name = entry.Alias,
                    Host = string.IsNullOrWhiteSpace(entry.HostName) ? entry.Alias : entry.HostName,
                    Port = entry.Port ?? 22,
                    Username = entry.User ?? Environment.UserName,
                    Auth = new AuthConfig
                    {
                        Type = string.IsNullOrWhiteSpace(entry.IdentityFile) ? "password" : "publicKey",
                        KeyPath = string.IsNullOrWhiteSpace(entry.IdentityFile) ? null : ExpandHome(entry.IdentityFile, home),
                    },
                    KeepAlive = new KeepAliveOptions
                    {
                        Enabled = true,
                        IntervalSec = entry.ServerAliveInterval is > 0 ? entry.ServerAliveInterval.Value : 30,
                    },
                    Options = new SessionOptions
                    {
                        Compression = entry.Compression ?? true,
                    },
                };
                if (!string.IsNullOrWhiteSpace(entry.ProxyJump))
                    pendingJumps.Add((session, entry.ProxyJump));

                _doc.Sessions.Add(session);
                byName[session.Name] = session;
                imported.Add(session);
                result.Imported++;
            }

            foreach ((Session session, string proxyJump) in pendingJumps)
            {
                List<string> hops = proxyJump
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                var resolved = new List<string>();
                foreach (string hop in hops)
                {
                    Session? target = byName.TryGetValue(hop, out Session? found)
                        ? found
                        : FindOrCreateJumpSession(hop, byName);
                    if (target is null)
                        continue;
                    if (target.Id == session.Id)
                        continue;
                    resolved.Add(target.Id);
                }
                session.JumpHosts = resolved;
            }

            Persist();
            result.Sessions = imported.Select(Clone).ToList();
            return result;
        }
    }

    private Session? FindOrCreateJumpSession(string hop, Dictionary<string, Session> byName)
    {
        if (byName.TryGetValue(hop, out Session? existing))
            return existing;

        // 支持 user@host:port 形式的 ProxyJump 目标
        string user = Environment.UserName;
        string host = hop;
        int port = 22;
        int at = hop.LastIndexOf('@');
        if (at > 0)
        {
            user = hop[..at];
            host = hop[(at + 1)..];
        }
        int colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host[(colon + 1)..], out int parsedPort))
        {
            port = parsedPort;
            host = host[..colon];
        }
        if (string.IsNullOrWhiteSpace(host))
            return null;

        var jump = new Session
        {
            Name = hop,
            Host = host,
            Port = port,
            Username = user,
        };
        _doc.Sessions.Add(jump);
        byName[jump.Name] = jump;
        return jump;
    }

    private static string ExpandHome(string path, string home)
    {
        string trimmed = path.Trim();
        if (trimmed == "~")
            return home;
        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            string rest = trimmed[2..].Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            return Path.Combine(home, rest);
        }
        return trimmed;
    }

    private SessionsDocument LoadCore()
    {
        try
        {
            SessionsDocument? loaded = JsonFile.Read<SessionsDocument>(_path);
            if (loaded is not null)
            {
                loaded.Groups ??= new List<SessionGroup>();
                loaded.Sessions ??= new List<Session>();
                foreach (Session s in loaded.Sessions)
                {
                    s.Auth ??= new AuthConfig();
                    s.Proxy ??= new ProxyConfig();
                    s.JumpHosts ??= new List<string>();
                    s.Terminal ??= new TerminalOptions();
                    s.KeepAlive ??= new KeepAliveOptions();
                    s.Forwarding ??= new List<ForwardRule>();
                    s.Options ??= new SessionOptions();
                }
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // 文件损坏：备份后从空文档开始，避免启动失败
            TryBackupCorrupt();
        }
        return new SessionsDocument();
    }

    private void TryBackupCorrupt()
    {
        try
        {
            if (!File.Exists(_path))
                return;
            Directory.CreateDirectory(_backupDir);
            string target = Path.Combine(_backupDir, $"sessions.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(_path, target, overwrite: true);
        }
        catch
        {
            // 备份失败不阻塞
        }
    }

    private void Persist()
    {
        try
        {
            if (File.Exists(_path))
            {
                Directory.CreateDirectory(_backupDir);
                string backup = Path.Combine(_backupDir, "sessions.bak.json");
                File.Copy(_path, backup, overwrite: true);
            }
        }
        catch
        {
            // 备份失败不影响主流程
        }
        JsonFile.Write(_path, _doc);
    }

    private static Session Clone(Session s) =>
        JsonSerializer.Deserialize<Session>(JsonFile.Serialize(s), JsonFile.Options) ?? new Session();

    private static SessionsDocument Clone(SessionsDocument d) =>
        JsonSerializer.Deserialize<SessionsDocument>(JsonFile.Serialize(d), JsonFile.Options) ?? new SessionsDocument();
}
