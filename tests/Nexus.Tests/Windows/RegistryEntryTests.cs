using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Nexus.Windows.Discovery;
using Xunit;

namespace Nexus.Tests.Windows;

public class RegistryEntryTests
{
    [Fact]
    public void An_entry_that_may_not_be_read_does_not_hide_the_others()
    {
        var path = $@"Software\NaRa Tests\{Guid.NewGuid():N}";
        using var key = Registry.CurrentUser.CreateSubKey(path);
        try
        {
            key.CreateSubKey("Open").Dispose();
            using (var closed = key.CreateSubKey("Closed"))
            {
                var rules = closed.GetAccessControl();
                rules.AddAccessRule(new RegistryAccessRule(WindowsIdentity.GetCurrent().User!, RegistryRights.QueryValues, AccessControlType.Deny));
                closed.SetAccessControl(rules);
            }
            Assert.ThrowsAny<Exception>(() => key.OpenSubKey("Closed"));
            Assert.Null(UninstallKeys.Entry(key, "Closed"));
            using var open = UninstallKeys.Entry(key, "Open");
            Assert.NotNull(open);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }
}
