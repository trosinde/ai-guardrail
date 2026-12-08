using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using AiGuardrail.Core.Ipc;

namespace AiGuardrail.Tests;

public class PipeAclTests
{
    [Fact]
    public void Windows_pipe_grants_access_to_the_current_user_only()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Pipe ACLs exist on Windows only; runs in the Windows CI job.");
            return;
        }

        Check();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Check()
    {
        var transport = new NamedPipeServerTransport("aig-acl-" + Guid.NewGuid().ToString("N")[..12]);
        using var server = transport.CreateWindows();
        var rules = server.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var rule = Assert.Single(rules);
        Assert.Equal(WindowsIdentity.GetCurrent().User, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.False(rule.IsInherited);
    }
}
