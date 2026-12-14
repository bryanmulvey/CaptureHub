using System.ComponentModel;
using System.Security.Claims;
using ModelContextProtocol.Server;

namespace CaptureHub.Spike.OAuthMcp;

/// <summary>Trivial tools: <c>echo</c> proves transport and schema, <c>whoami</c> proves the token subject reaches the tool.</summary>
[McpServerToolType]
public sealed class McpSpikeTools(IHttpContextAccessor accessor)
{
    [McpServerTool(Name = "echo", ReadOnly = true), Description("Echoes the message.")]
    public static string Echo([Description("Text to echo")] string message) => message;

    [McpServerTool(Name = "whoami", ReadOnly = true), Description("Returns the authenticated subject and granted scopes.")]
    public string WhoAmI()
    {
        var user = accessor.HttpContext?.User ?? throw new InvalidOperationException("no principal");
        var scopes = string.Join(' ', user.FindAll("oi_scp").Select(c => c.Value).Order());
        return $"sub={user.FindFirstValue("sub")};scopes={scopes}";
    }
}
