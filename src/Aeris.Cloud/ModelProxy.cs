using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aeris.Cloud;

// Only the protected string belongs in the settings file, including when disabled.
public sealed class ModelProxy(bool enabled, string scheme, string host, int port, string user, string password)
{
    public bool Enabled { get; } = enabled;
    public string Scheme { get; } = scheme;
    public string Host { get; } = host;
    public int Port { get; } = port;
    public string User { get; } = user;
    public string Password { get; } = password;

    Uri Address()
    {
        if (Scheme is not ("http" or "https" or "socks5") || string.IsNullOrWhiteSpace(Host) ||
            Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65535)
            throw new FormatException(CloudLocale.T(
                "Укажите адрес прокси без протокола и порт от 1 до 65535.",
                "Enter the proxy host without protocol and a port from 1 to 65535."));
        if (User == null || Password == null || User.Contains(':') ||
            User.Length == 0 && Password.Length != 0 || User.Any(char.IsControl) || Password.Any(char.IsControl))
            throw new FormatException(CloudLocale.T("Проверьте логин и пароль прокси.", "Check proxy username and password."));
        return new UriBuilder(Scheme, Host, Port).Uri;
    }

    sealed class Route(Uri address, ICredentials? credentials) : IWebProxy
    {
        public ICredentials? Credentials { get; set; } = credentials;
        public bool IsBypassed(Uri host) => host.IsLoopback;
        public Uri GetProxy(Uri destination) => IsBypassed(destination) ? destination : address;
    }

    public IWebProxy? Create() => Enabled
        ? new Route(Address(), User.Length == 0 ? null : new NetworkCredential(User, Password))
        : null;

    [SupportedOSPlatform("windows")]
    public string Protect()
    {
        _ = Address();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this);
        try { return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { throw new IOException(CloudLocale.T("Не удалось защитить настройки прокси.", "Failed to encrypt proxy settings.")); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    [SupportedOSPlatform("windows")]
    public static ModelProxy? Read(string? saved)
    {
        if (saved == null) return null;
        try
        {
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser);
            try
            {
                var value = JsonSerializer.Deserialize<ModelProxy>(bytes) ?? throw new JsonException();
                _ = value.Address();
                return value;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            throw new InvalidDataException(CloudLocale.T("Сохраните параметры прокси заново в разделе «Модели».", "Re-save proxy settings in Models & Network."));
        }
    }
}
