using System.Text.RegularExpressions;
using GamingVpnOptimizer.Core.Interfaces;

namespace GamingVpnOptimizer.Security;

public sealed partial class SensitiveDataRedactor : ISensitiveDataRedactor
{
    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        string result = input;
        result = WireGuardKeyRegex().Replace(result, "$1= [REDACTED]");
        result = SecretKeyValueRegex().Replace(result, "$1=[REDACTED]");
        result = BearerTokenRegex().Replace(result, "$1[REDACTED]");
        result = PemPrivateKeyBlockRegex().Replace(result, "-----BEGIN PRIVATE KEY-----\n[REDACTED]\n-----END PRIVATE KEY-----");
        result = OpenVpnKeyTagRegex().Replace(result, "<$1>\n[REDACTED]\n</$1>");
        return result;
    }

    [GeneratedRegex(@"(?im)^(\s*(?:PrivateKey|PresharedKey)\s*)=\s*.+$")]
    private static partial Regex WireGuardKeyRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|api[_-]?key|access[_-]?token|secret|token)\s*[:=]\s*[^\s,;""']+")]
    private static partial Regex SecretKeyValueRegex();

    [GeneratedRegex(@"(?i)(Authorization\s*:\s*Bearer\s+)[A-Za-z0-9\-\._~\+\/]+=*")]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.IgnoreCase)]
    private static partial Regex PemPrivateKeyBlockRegex();

    [GeneratedRegex(@"<(key|tls-auth|tls-crypt|tls-crypt-v2)>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex OpenVpnKeyTagRegex();
}

