using System.Collections.Generic;
using System.Runtime.Serialization;

namespace OrbitLauncher.Models
{
    /// <summary>
    /// Root persisted configuration for OrbitLauncher, storing floating orb position,
    /// user preferences, categories, and ordered shortcut entries.
    /// </summary>
    [DataContract]
    public class LauncherConfig
    {
        public LauncherConfig()
        {
            Version = 1;
            ActiveCategory = "All";
            CollapseOnLaunch = true;
            ShowAppLabels = false;
            StartWithWindows = false;
            Categories = new List<string>();
            Apps = new List<AppEntry>();
        }

        [DataMember(Order = 0)]
        public int Version { get; set; }

        [DataMember(Order = 1)]
        public bool HasSavedPosition { get; set; }

        /// <summary>
        /// Physical virtual-screen X coordinate of the floating orb's visual center.
        /// </summary>
        [DataMember(Order = 2)]
        public double OrbCenterXPx { get; set; }

        /// <summary>
        /// Physical virtual-screen Y coordinate of the floating orb's visual center.
        /// </summary>
        [DataMember(Order = 3)]
        public double OrbCenterYPx { get; set; }

        [DataMember(Order = 4)]
        public bool StartWithWindows { get; set; }

        [DataMember(Order = 5)]
        public bool ShowAppLabels { get; set; }

        [DataMember(Order = 6)]
        public bool CollapseOnLaunch { get; set; }

        [DataMember(Order = 7)]
        public string ActiveCategory { get; set; }

        [DataMember(Order = 8)]
        public List<string> Categories { get; set; }

        [DataMember(Order = 9)]
        public List<AppEntry> Apps { get; set; }

        [DataMember(Order = 10)]
        public bool HasSeededBluetoothTool { get; set; }

        [DataMember(Order = 11)]
        public bool HasSeededCaptureTools { get; set; }

        [DataMember(Order = 12)]
        public bool HasSeededRecycleBinTool { get; set; }
    }
}
