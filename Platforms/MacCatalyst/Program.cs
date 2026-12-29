using System.Runtime.InteropServices;
using UIKit;

namespace AIUsageMonitor
{
    public class Program
    {
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "umask")]
        private static extern ushort SetCreationMask(ushort mask);

        static void Main(string[] args)
        {
            // Keep newly written account data private, including files written by CLI children.
            const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            SetCreationMask((ushort)others);
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
    }
}
