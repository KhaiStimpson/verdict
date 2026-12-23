using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Session;

namespace DumpDebugger.Mcp;

/// <summary>The MCP server's persisted choices. Off until the user turns it on; the choice then sticks across launches.</summary>
public sealed record McpSettings(bool Enabled, int Port, bool AllowDacDownload, string Token)
{
    public const int DefaultPort = 47600;
}

/// <summary>
/// The <c>Mcp</c> section of settings.json (<see cref="SettingsStore"/>). The token is the only
/// secret: it is stored encrypted for the current Windows user (DPAPI) and stays the same across
/// launches so client configurations keep working until the user regenerates it. The section is
/// carried over from the pre-Sagaro mcp.json on first run, token included.
/// </summary>
/// <param name="filePath">The settings file; the per-user one when null (tests point it elsewhere).</param>
public sealed class McpSettingsStore(string? filePath = null)
{
    public const string Section = "Mcp";

    private readonly SettingsStore _file = filePath is null ? SettingsStore.Default : new SettingsStore(filePath);

    public McpSettings Load()
    {
        try
        {
            if (_file.ReadSection<Stored>(Section) is { } stored)
            {
                var token = Unprotect(stored.Token);
                var settings = new McpSettings(stored.Enabled, ValidPort(stored.Port) ? stored.Port : McpSettings.DefaultPort, stored.AllowDacDownload, token ?? NewToken());
                if (token is null)
                {
                    TrySave(settings);
                }

                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable settings: start again from the safe default (off).
        }

        var fresh = new McpSettings(false, McpSettings.DefaultPort, false, NewToken());
        TrySave(fresh);
        return fresh;
    }

    /// <summary>
    /// Loading happens as the app starts, so it doesn't wait for a busy file: one that can't be
    /// written costs only this session's token.
    /// </summary>
    private void TrySave(McpSettings settings)
    {
        try
        {
            _file.WriteSection(Section, ToStored(settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public Task SaveAsync(McpSettings settings) => _file.WriteSectionAsync(Section, ToStored(settings));

    private static Stored ToStored(McpSettings settings) =>
        new(settings.Enabled, settings.Port, settings.AllowDacDownload, Protect(settings.Token));

    public static bool ValidPort(int port) => port is >= 1024 and <= 65535;

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Protect(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        return OperatingSystem.IsWindows()
            ? "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser))
            : "plain:" + Convert.ToBase64String(bytes);
    }

    private static string? Unprotect(string? stored)
    {
        try
        {
            if (stored is null)
            {
                return null;
            }

            if (stored.StartsWith("dpapi:", StringComparison.Ordinal) && OperatingSystem.IsWindows())
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), null, DataProtectionScope.CurrentUser));
            }

            return stored.StartsWith("plain:", StringComparison.Ordinal) ? Encoding.UTF8.GetString(Convert.FromBase64String(stored[6..])) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // copied from another user or machine: issue a new token
        }
    }

    private sealed record Stored(bool Enabled, int Port, bool AllowDacDownload, string? Token);
}
