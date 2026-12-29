using System.Runtime.InteropServices;
using Foundation;

namespace AIUsageMonitor.Services;

// A Catalyst ad-hoc signature has no default keychain access group.
// Check the running signature without writing a test secret to the user's vault.
internal static class MacKeychain
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";

    [DllImport(Security)]
    private static extern IntPtr SecTaskCreateFromSelf(IntPtr allocator);
    [DllImport(Security)]
    private static extern IntPtr SecTaskCopyValueForEntitlement(IntPtr task, IntPtr name, IntPtr error);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr value);

    internal static bool HasAccessGroup { get; } = CheckAccessGroup();

    private static bool CheckAccessGroup()
    {
        var task = SecTaskCreateFromSelf(IntPtr.Zero);
        if (task == IntPtr.Zero) return false;
        try
        {
            foreach (var key in new[] { "com.apple.application-identifier", "application-identifier", "keychain-access-groups" })
            {
                using var name = new NSString(key);
                var value = SecTaskCopyValueForEntitlement(task, name.Handle, IntPtr.Zero);
                if (value == IntPtr.Zero) continue;
                CFRelease(value);
                return true;
            }
            return false;
        }
        finally { CFRelease(task); }
    }
}
