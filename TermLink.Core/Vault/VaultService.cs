using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TermLink.Core.Sessions;

namespace TermLink.Core.Vault;

/// <summary>
/// 凭据保险箱：密码、私钥口令、代理密码统一加密存放在 vault.dat。
/// 两种模式：
///  - dpapi：随机数据密钥由 Windows DPAPI（当前用户）保护，启动自动解锁；
///  - master：数据密钥由主密码经 PBKDF2-SHA512 派生，需要 Unlock(password)，可 Lock 锁定。
/// 明文只在内存中存在，锁定后清零。
/// </summary>
public sealed class VaultService
{
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("TermLink.Vault.v1");
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly object _gate = new();
    private readonly string _path;
    private byte[]? _key;
    private VaultPayload? _payload;
    private VaultFile? _header;
    private bool _manuallyLocked;

    public VaultService(string? path = null)
    {
        _path = path ?? AppPaths.VaultFile;
        TryAutoUnlock();
    }

    public VaultStatus Status()
    {
        lock (_gate)
        {
            VaultFile? header = _header ?? TryReadHeader();
            bool initialized = header is not null;
            string mode = header?.Mode ?? "dpapi";
            bool locked = _key is null || _payload is null;
            return new VaultStatus
            {
                Initialized = initialized,
                Locked = locked,
                HasMasterPassword = initialized && mode == "master",
                Mode = mode,
                EntryCount = locked ? 0 : _payload!.Entries.Count,
            };
        }
    }

    public bool IsLocked => _key is null || _payload is null;

    /// <summary>启动时：无文件视为空保险箱（已解锁）；dpapi 自动解锁；master 保持锁定。</summary>
    private void TryAutoUnlock()
    {
        lock (_gate)
        {
            VaultFile? header = TryReadHeader();
            if (header is null)
            {
                _key = RandomNumberGenerator.GetBytes(KeySize);
                _payload = new VaultPayload();
                _manuallyLocked = false;
                return;
            }
            _header = header;
            if (header.Mode == "dpapi")
            {
                try
                {
                    byte[] key = UnprotectKey(header);
                    _payload = DecryptPayload(header, key);
                    _key = key;
                    _manuallyLocked = false;
                }
                catch
                {
                    // DPAPI 解不开（换用户/换机器/文件损坏）：保持锁定，等用户处理
                    _key = null;
                    _payload = null;
                }
            }
        }
    }

    public void Unlock(string? password)
    {
        lock (_gate)
        {
            VaultFile? header = _header ?? TryReadHeader();
            if (header is null)
            {
                _key = RandomNumberGenerator.GetBytes(KeySize);
                _payload = new VaultPayload();
                _manuallyLocked = false;
                return;
            }
            _header = header;
            if (header.Mode == "dpapi")
            {
                byte[] key = UnprotectKey(header);
                _payload = DecryptPayload(header, key);
                _key = key;
                _manuallyLocked = false;
                return;
            }

            if (string.IsNullOrEmpty(password))
                throw new VaultPasswordException();
            byte[] derived = DeriveKey(password, Convert.FromBase64String(header.Salt ?? ""), header.Iterations);
            try
            {
                VaultPayload payload = DecryptPayload(header, derived);
                _key = derived;
                _payload = payload;
                _manuallyLocked = false;
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(derived);
                throw new VaultPasswordException();
            }
        }
    }

    public void Lock()
    {
        lock (_gate)
        {
            // dpapi 模式没有主密码可校验，锁定无意义，仅 master 模式生效
            if (_header is not null && _header.Mode != "master")
                return;
            ZeroAndClear();
            _manuallyLocked = true;
        }
    }

    public void SetMasterPassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
            throw new ArgumentException("主密码至少 6 位", nameof(password));
        lock (_gate)
        {
            EnsureUnlocked();
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            const int iterations = 600000;
            byte[] key = DeriveKey(password, salt, iterations);
            VaultFile header = EncryptPayload(_payload!, key, "master");
            header.Salt = Convert.ToBase64String(salt);
            header.Iterations = iterations;
            header.ProtectedKey = null;
            SaveHeader(header);
            CryptographicOperations.ZeroMemory(_key!);
            _key = key;
            _header = header;
        }
    }

    public void RemoveMasterPassword()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            byte[] key = RandomNumberGenerator.GetBytes(KeySize);
            VaultFile header = EncryptPayload(_payload!, key, "dpapi");
            header.ProtectedKey = ProtectKey(key);
            SaveHeader(header);
            CryptographicOperations.ZeroMemory(_key!);
            _key = key;
            _header = header;
        }
    }

    public string SetSecret(string id, string kind, string value, string? label = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            id = IdGen.New("cred");
        lock (_gate)
        {
            EnsureUnlocked();
            _payload!.Entries[id] = new VaultEntry
            {
                Kind = kind,
                Value = value,
                Label = label,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            Persist();
            return id;
        }
    }

    public string? GetSecret(string id)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _payload!.Entries.TryGetValue(id, out VaultEntry? entry) ? entry.Value : null;
        }
    }

    public bool DeleteSecret(string id)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (!_payload!.Entries.Remove(id))
                return false;
            Persist();
            return true;
        }
    }

    private void EnsureUnlocked()
    {
        if (_key is null || _payload is null)
            throw new VaultLockedException();
        if (_manuallyLocked)
            throw new VaultLockedException();
    }

    private void ZeroAndClear()
    {
        if (_key is not null)
            CryptographicOperations.ZeroMemory(_key);
        _key = null;
        _payload = null;
    }

    private VaultFile? TryReadHeader()
    {
        try
        {
            return JsonFile.Read<VaultFile>(_path);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private void Persist()
    {
        VaultFile header;
        if (_header is null)
        {
            header = EncryptPayload(_payload!, _key!, "dpapi");
            header.ProtectedKey = ProtectKey(_key!);
        }
        else if (_header.Mode == "dpapi")
        {
            header = EncryptPayload(_payload!, _key!, "dpapi");
            header.ProtectedKey = ProtectKey(_key!);
        }
        else
        {
            header = EncryptPayload(_payload!, _key!, "master");
            header.Salt = _header.Salt;
            header.Iterations = _header.Iterations;
        }
        SaveHeader(header);
    }

    private void SaveHeader(VaultFile header)
    {
        JsonFile.Write(_path, header);
        _header = header;
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Math.Max(100000, iterations),
            HashAlgorithmName.SHA512,
            KeySize);

    private static VaultFile EncryptPayload(VaultPayload payload, byte[] key, string mode)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(payload, JsonFile.Options);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plain, cipher, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
        return new VaultFile
        {
            Version = 1,
            Mode = mode,
            Nonce = Convert.ToBase64String(nonce),
            Ciphertext = Convert.ToBase64String(cipher),
            Tag = Convert.ToBase64String(tag),
        };
    }

    private static VaultPayload DecryptPayload(VaultFile header, byte[] key)
    {
        byte[] nonce = Convert.FromBase64String(header.Nonce);
        byte[] cipher = Convert.FromBase64String(header.Ciphertext);
        byte[] tag = Convert.FromBase64String(header.Tag);
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            return JsonSerializer.Deserialize<VaultPayload>(plain, JsonFile.Options) ?? new VaultPayload();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static string ProtectKey(byte[] key)
    {
#pragma warning disable CA1416
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI 仅支持 Windows，请改用主密码模式");
        byte[] protectedBytes = ProtectedData.Protect(key, DpapiEntropy, DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
        return Convert.ToBase64String(protectedBytes);
    }

    private static byte[] UnprotectKey(VaultFile header)
    {
#pragma warning disable CA1416
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI 仅支持 Windows，请改用主密码模式");
        byte[] protectedBytes = Convert.FromBase64String(header.ProtectedKey ?? "");
        return ProtectedData.Unprotect(protectedBytes, DpapiEntropy, DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
    }
}
