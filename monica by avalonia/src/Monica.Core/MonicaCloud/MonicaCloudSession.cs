using System.Security.Cryptography;
using Monica.Core.Services;

namespace Monica.Core.MonicaCloud;

public sealed class MonicaCloudAccountSecrets : IDisposable
{
    private bool _disposed;

    public MonicaCloudAccountSecrets(
        string accessToken,
        string refreshToken,
        byte[] userKey,
        string accountId,
        string email)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        UserKey = (byte[])userKey.Clone();
        AccountId = accountId;
        Email = email;
    }

    public string AccessToken { get; }
    public string RefreshToken { get; }
    public byte[] UserKey { get; }
    public string AccountId { get; }
    public string Email { get; }

    public MonicaCloudAccountSecrets Clone()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new MonicaCloudAccountSecrets(AccessToken, RefreshToken, UserKey, AccountId, Email);
    }

    public MonicaCloudAccountSecrets WithTokens(string accessToken, string refreshToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new MonicaCloudAccountSecrets(accessToken, refreshToken, UserKey, AccountId, Email);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(UserKey);
        _disposed = true;
    }
}

public interface IMonicaCloudSessionManager
{
    bool HasSession { get; }
    void Open(MonicaCloudAccountSecrets secrets, DateTimeOffset? accessTokenExpiresAt);
    void UpdateTokens(string expectedRefreshToken, string accessToken, string refreshToken, DateTimeOffset? accessTokenExpiresAt);
    bool TryCreateLease(out MonicaCloudSessionLease? lease);
    void Clear();
}

public sealed class MonicaCloudSessionManager(IVaultSessionService vaultSessionService) :
    IMonicaCloudSessionManager,
    IDisposable
{
    private readonly object _sync = new();
    private readonly HashSet<MonicaCloudSessionLease> _leases = [];
    private CancellationTokenRegistration _vaultLockRegistration;
    private SessionState? _session;

    public bool HasSession
    {
        get
        {
            lock (_sync)
            {
                return _session is not null;
            }
        }
    }

    public void Open(MonicaCloudAccountSecrets secrets, DateTimeOffset? accessTokenExpiresAt)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        if (!vaultSessionService.IsUnlocked)
        {
            throw new InvalidOperationException("The Monica vault must be unlocked before opening a Monica Cloud session.");
        }

        var sessionCancellation = vaultSessionService.SessionCancellationToken;
        lock (_sync)
        {
            ClearUnsafe(disposeRegistration: true);
            if (sessionCancellation.IsCancellationRequested)
            {
                throw new InvalidOperationException("The Monica vault session is no longer active.");
            }

            _session = new SessionState(secrets.Clone(), accessTokenExpiresAt);
            _vaultLockRegistration = sessionCancellation.Register(
                static state => ((MonicaCloudSessionManager)state!).ClearFromVaultLock(),
                this);
        }
    }

    public void UpdateTokens(
        string expectedRefreshToken,
        string accessToken,
        string refreshToken,
        DateTimeOffset? accessTokenExpiresAt)
    {
        lock (_sync)
        {
            if (_session is null || !string.Equals(_session.Secrets.RefreshToken, expectedRefreshToken, StringComparison.Ordinal))
            {
                return;
            }

            var updated = _session.Secrets.WithTokens(accessToken, refreshToken);
            _session.Dispose();
            _session = new SessionState(updated, accessTokenExpiresAt);
        }
    }

    public bool TryCreateLease(out MonicaCloudSessionLease? lease)
    {
        lock (_sync)
        {
            if (_session is null)
            {
                lease = null;
                return false;
            }

            lease = new MonicaCloudSessionLease(_session.Secrets.Clone(), _session.AccessTokenExpiresAt, ReleaseLease);
            _leases.Add(lease);
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            ClearUnsafe(disposeRegistration: true);
        }
    }

    public void Dispose() => Clear();

    private void ClearFromVaultLock()
    {
        lock (_sync)
        {
            ClearUnsafe(disposeRegistration: false);
        }
    }

    private void ClearUnsafe(bool disposeRegistration)
    {
        foreach (var lease in _leases.ToArray())
        {
            lease.DisposeFromOwner();
        }

        _leases.Clear();
        _session?.Dispose();
        _session = null;
        if (disposeRegistration)
        {
            _vaultLockRegistration.Dispose();
        }

        _vaultLockRegistration = default;
    }

    private void ReleaseLease(MonicaCloudSessionLease lease)
    {
        lock (_sync)
        {
            _leases.Remove(lease);
        }
    }

    private sealed record SessionState(MonicaCloudAccountSecrets Secrets, DateTimeOffset? AccessTokenExpiresAt) : IDisposable
    {
        public void Dispose() => Secrets.Dispose();
    }
}

public sealed class MonicaCloudSessionLease : IDisposable
{
    private readonly object _sync = new();
    private readonly Action<MonicaCloudSessionLease> _release;
    private MonicaCloudAccountSecrets? _secrets;

    internal MonicaCloudSessionLease(
        MonicaCloudAccountSecrets secrets,
        DateTimeOffset? accessTokenExpiresAt,
        Action<MonicaCloudSessionLease> release)
    {
        _secrets = secrets;
        AccessTokenExpiresAt = accessTokenExpiresAt;
        _release = release;
    }

    public MonicaCloudAccountSecrets Secrets
    {
        get
        {
            lock (_sync)
            {
                return _secrets ?? throw new ObjectDisposedException(nameof(MonicaCloudSessionLease));
            }
        }
    }

    public DateTimeOffset? AccessTokenExpiresAt { get; }

    public void Dispose()
    {
        MonicaCloudAccountSecrets? secrets;
        lock (_sync)
        {
            secrets = _secrets;
            _secrets = null;
        }

        if (secrets is not null)
        {
            secrets.Dispose();
            _release(this);
        }
    }

    internal void DisposeFromOwner()
    {
        MonicaCloudAccountSecrets? secrets;
        lock (_sync)
        {
            secrets = _secrets;
            _secrets = null;
        }

        secrets?.Dispose();
    }
}
