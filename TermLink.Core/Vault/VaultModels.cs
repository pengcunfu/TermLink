namespace TermLink.Core.Vault;

public static class SecretRef
{
    public const string Prefix = "vault://";

    public static string Create(string id) => Prefix + id;

    public static string? TryGetId(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        string id = reference[Prefix.Length..].Trim();
        return id.Length == 0 ? null : id;
    }
}

public sealed class VaultEntry
{
    public string Kind { get; set; } = "password";
    public string Value { get; set; } = "";
    public string? Label { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class VaultPayload
{
    public Dictionary<string, VaultEntry> Entries { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>vault.dat 文件头与密文。明文（VaultPayload JSON）用 AES-256-GCM 加密。</summary>
public sealed class VaultFile
{
    public int Version { get; set; } = 1;
    /// <summary>dpapi | master</summary>
    public string Mode { get; set; } = "dpapi";
    public string? Salt { get; set; }
    public int Iterations { get; set; } = 600000;
    public string Nonce { get; set; } = "";
    public string Ciphertext { get; set; } = "";
    public string Tag { get; set; } = "";
    /// <summary>dpapi 模式：数据密钥经 DPAPI 加密后的结果。</summary>
    public string? ProtectedKey { get; set; }
}

public sealed class VaultStatus
{
    public bool Initialized { get; set; }
    public bool Locked { get; set; }
    public bool HasMasterPassword { get; set; }
    public string Mode { get; set; } = "dpapi";
    public int EntryCount { get; set; }
}

public sealed class VaultLockedException : InvalidOperationException
{
    public VaultLockedException() : base("凭据保险箱已锁定，请先解锁") { }
}

public sealed class VaultPasswordException : UnauthorizedAccessException
{
    public VaultPasswordException() : base("主密码错误") { }
}
