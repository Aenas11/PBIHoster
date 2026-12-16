using System.Security.Cryptography;
using System.Text;

namespace ReportTree.Server.Security;

public static class ExternalIdentity
{
    public static string BuildUsername(string providerId, string subject)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{providerId.Trim().ToLowerInvariant()}:{subject.Trim()}"));
        var hash = Convert.ToHexString(bytes).ToLowerInvariant()[..20];
        return $"oidc_{providerId.Trim().ToLowerInvariant()}_{hash}";
    }
}
