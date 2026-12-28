using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Portal
{
    internal static class PortalIcons
    {
        internal static readonly Icon Small = Load(SystemInformation.SmallIconSize);
        internal static readonly Icon Window = Load(new Size(32,32));
        internal static readonly Icon Large = Load(new Size(64,64));

        private static Icon Load(Size size)
        {
            using (Stream source = typeof(PortalIcons).Assembly.GetManifestResourceStream("Portal.TrayIcon"))
            {
                if (source == null) return SystemIcons.Application;
                using (Icon icon = new Icon(source, size)) return (Icon)icon.Clone();
            }
        }
    }

}
