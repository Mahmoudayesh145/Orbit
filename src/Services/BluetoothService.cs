using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation;

namespace OrbitLauncher.Services
{
    public sealed class BluetoothDeviceItem : INotifyPropertyChanged
    {
        private bool _isConnected;
        private bool _isBusy;
        private bool _radioEnabled;
        private int? _batteryPercent;
        private ImageSource _icon;

        public string Id { get; set; }
        public string Name { get; set; }
        public string AddressHex { get; set; }
        public ulong AddressUlong { get; set; }
        public string CategoryKey { get; set; }
        public string DeviceKindLabel { get; set; }
        public int EntranceIndex { get; set; }

        public ImageSource Icon
        {
            get { return _icon; }
            set { if (_icon != value) { _icon = value; OnChanged("Icon"); } }
        }

        public bool IsConnected
        {
            get { return _isConnected; }
            set
            {
                if (_isConnected != value)
                {
                    _isConnected = value;
                    OnChanged("IsConnected");
                    OnChanged("StatusText");
                    OnChanged("ActionLabel");
                }
            }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            set
            {
                if (_isBusy != value)
                {
                    _isBusy = value;
                    OnChanged("IsBusy");
                    OnChanged("StatusText");
                    OnChanged("ActionLabel");
                }
            }
        }

        public bool RadioEnabled
        {
            get { return _radioEnabled; }
            set
            {
                if (_radioEnabled != value)
                {
                    _radioEnabled = value;
                    OnChanged("RadioEnabled");
                    OnChanged("StatusText");
                }
            }
        }

        public int? BatteryPercent
        {
            get { return _batteryPercent; }
            set
            {
                if (_batteryPercent != value)
                {
                    _batteryPercent = value;
                    OnChanged("BatteryPercent");
                    OnChanged("StatusText");
                }
            }
        }

        public string StatusText
        {
            get
            {
                if (_isBusy)
                {
                    return _isConnected ? "Disconnecting..." : "Connecting...";
                }
                if (_isConnected)
                {
                    return _batteryPercent.HasValue
                        ? "Connected • " + _batteryPercent.Value + "% battery"
                        : "Connected";
                }
                if (!_radioEnabled)
                {
                    return "Off • Click Connect to wake";
                }
                return "Paired • Ready";
            }
        }

        public string ActionLabel
        {
            get
            {
                if (_isBusy) return "...";
                return _isConnected ? "Disconnect" : "Connect";
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public sealed class BluetoothStatusSnapshot
    {
        public bool HasRadio { get; set; }
        public bool RadioEnabled { get; set; }
        public string ErrorMessage { get; set; }
        public List<BluetoothDeviceItem> Devices { get; set; }
    }

    public sealed class BluetoothActionResult
    {
        public bool Success { get; set; }
        public bool RadioEnabled { get; set; }
        public bool IsConnected { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Native Windows 10/11 Bluetooth controller: reads/toggles Bluetooth Radio via WinRT,
    /// discovers paired Classic/BLE devices (earbuds, AirPods, speakers, peripherals), reads battery info,
    /// and connects/disconnects audio and HID endpoints using CoreAudio KSPROPSETID_BtAudio and BluetoothApis.dll.
    /// </summary>
    public static class BluetoothService
    {
        private static readonly Guid KsPropSetBtAudio = new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
        private static readonly Guid IidDeviceTopology = new Guid("2A07407E-6497-4A18-9787-32F79BD0D98F");
        private static readonly Guid IidKsControl = new Guid("28F54685-06FD-11D2-B27A-00A0C9223196");
        private static readonly Guid ClsidMmDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");

        private static readonly Guid[] ConnectServiceGuids = new Guid[]
        {
            new Guid("0000110B-0000-1000-8000-00805F9B34FB"), // AudioSink (A2DP)
            new Guid("0000111E-0000-1000-8000-00805F9B34FB"), // Handsfree (HFP)
            new Guid("00001108-0000-1000-8000-00805F9B34FB"), // Headset
            new Guid("0000110C-0000-1000-8000-00805F9B34FB"), // AVRemoteControlTarget
            new Guid("00001124-0000-1000-8000-00805F9B34FB")  // HumanInterfaceDevice
        };

        private static readonly Dictionary<string, ImageSource> _iconCache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static BluetoothStatusSnapshot GetStatusSnapshot()
        {
            return RunOnMta(delegate()
            {
                return GetStatusSnapshotCore();
            });
        }

        private static BluetoothStatusSnapshot GetStatusSnapshotCore()
        {
            BluetoothStatusSnapshot snapshot = new BluetoothStatusSnapshot
            {
                Devices = new List<BluetoothDeviceItem>()
            };

            try
            {
                Radio btRadio = FindBluetoothRadio();
                snapshot.HasRadio = btRadio != null;
                snapshot.RadioEnabled = btRadio != null && btRadio.State == RadioState.On;

                Dictionary<string, Win32BtInfo> win32ByAddr = snapshot.RadioEnabled
                    ? EnumerateWin32Devices()
                    : new Dictionary<string, Win32BtInfo>(StringComparer.OrdinalIgnoreCase);

                HashSet<string> activeAudioEndpoints = snapshot.RadioEnabled
                    ? GetActiveAudioFriendlyNames()
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                Dictionary<string, int> batteryByMac = snapshot.RadioEnabled
                    ? ReadBluetoothBatteryLevels()
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                List<AepBtInfo> aepList = EnumeratePairedAepDevices();
                Dictionary<string, BluetoothDeviceItem> dedup = new Dictionary<string, BluetoothDeviceItem>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < aepList.Count; i++)
                {
                    AepBtInfo aep = aepList[i];
                    string key = !string.IsNullOrEmpty(aep.AddressHex) ? aep.AddressHex : aep.Id;
                    if (string.IsNullOrEmpty(key) || dedup.ContainsKey(key)) continue;

                    Win32BtInfo w32;
                    win32ByAddr.TryGetValue(aep.AddressHex ?? string.Empty, out w32);

                    bool endpointActive = IsAnyNameMatch(activeAudioEndpoints, aep.Name);
                    bool connected = snapshot.RadioEnabled &&
                                     (aep.IsConnected || (w32 != null && w32.Connected) || endpointActive);

                    uint cod = w32 != null ? w32.ClassOfDevice : 0u;
                    string catKey = InferDeviceCategoryKey(aep.Name, cod, endpointActive || HasKnownBluetoothAudioEndpoint(aep.Name, aep.AddressHex));
                    int? battery = null;
                    int bVal;
                    if (connected && !string.IsNullOrEmpty(aep.AddressHex) && batteryByMac.TryGetValue(aep.AddressHex, out bVal))
                    {
                        battery = bVal;
                    }

                    BluetoothDeviceItem item = new BluetoothDeviceItem
                    {
                        Id = aep.Id,
                        Name = string.IsNullOrWhiteSpace(aep.Name) ? (w32 != null ? w32.Name : "Bluetooth Device") : aep.Name.Trim(),
                        AddressHex = aep.AddressHex ?? string.Empty,
                        AddressUlong = ParseMacUlong(aep.AddressHex),
                        CategoryKey = catKey,
                        DeviceKindLabel = FormatCategoryLabel(catKey),
                        IsConnected = connected,
                        RadioEnabled = snapshot.RadioEnabled,
                        BatteryPercent = battery,
                        Icon = GetDeviceCategoryIcon(catKey, connected)
                    };
                    dedup[key] = item;
                }

                // Add any Win32 devices not returned by AEP query
                foreach (KeyValuePair<string, Win32BtInfo> kvp in win32ByAddr)
                {
                    if (dedup.ContainsKey(kvp.Key)) continue;
                    Win32BtInfo w32 = kvp.Value;
                    bool endpointActive = IsAnyNameMatch(activeAudioEndpoints, w32.Name);
                    bool connected = snapshot.RadioEnabled && (w32.Connected || endpointActive);
                    string catKey = InferDeviceCategoryKey(w32.Name, w32.ClassOfDevice, endpointActive);
                    int? battery = null;
                    int bVal;
                    if (connected && batteryByMac.TryGetValue(kvp.Key, out bVal))
                    {
                        battery = bVal;
                    }

                    dedup[kvp.Key] = new BluetoothDeviceItem
                    {
                        Id = kvp.Key,
                        Name = w32.Name,
                        AddressHex = kvp.Key,
                        AddressUlong = w32.Address,
                        CategoryKey = catKey,
                        DeviceKindLabel = FormatCategoryLabel(catKey),
                        IsConnected = connected,
                        RadioEnabled = snapshot.RadioEnabled,
                        BatteryPercent = battery,
                        Icon = GetDeviceCategoryIcon(catKey, connected)
                    };
                }

                List<BluetoothDeviceItem> list = new List<BluetoothDeviceItem>(dedup.Values);
                list.Sort(delegate(BluetoothDeviceItem a, BluetoothDeviceItem b)
                {
                    int c = b.IsConnected.CompareTo(a.IsConnected);
                    if (c != 0) return c;
                    bool aAudio = string.Equals(a.CategoryKey, "audio", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(a.CategoryKey, "speaker", StringComparison.OrdinalIgnoreCase);
                    bool bAudio = string.Equals(b.CategoryKey, "audio", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(b.CategoryKey, "speaker", StringComparison.OrdinalIgnoreCase);
                    if (aAudio != bAudio) return bAudio.CompareTo(aAudio);
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                for (int i = 0; i < list.Count; i++)
                {
                    list[i].EntranceIndex = i;
                }

                snapshot.Devices = list;
            }
            catch (Exception ex)
            {
                snapshot.ErrorMessage = ex.Message;
            }

            return snapshot;
        }

        public static BluetoothActionResult SetRadioEnabled(bool enable)
        {
            return RunOnMta(delegate()
            {
                return SetRadioEnabledCore(enable);
            });
        }

        private static BluetoothActionResult SetRadioEnabledCore(bool enable)
        {
            try
            {
                Radio btRadio = FindBluetoothRadio();
                if (btRadio == null)
                {
                    return new BluetoothActionResult
                    {
                        Success = false,
                        RadioEnabled = false,
                        Message = "No Bluetooth adapter found on this PC."
                    };
                }

                try
                {
                    RadioAccessStatus access = AwaitWinRtOp(Radio.RequestAccessAsync(), 4000);
                    if (access != RadioAccessStatus.Allowed && access != RadioAccessStatus.Unspecified)
                    {
                        return new BluetoothActionResult
                        {
                            Success = false,
                            RadioEnabled = btRadio.State == RadioState.On,
                            Message = "Windows denied permission to control Bluetooth radio."
                        };
                    }
                }
                catch
                {
                    // Desktop Win32 apps may not require RequestAccessAsync; proceed to SetStateAsync.
                }

                RadioAccessStatus result = AwaitWinRtOp(
                    btRadio.SetStateAsync(enable ? RadioState.On : RadioState.Off),
                    6000);

                RadioState desired = enable ? RadioState.On : RadioState.Off;
                for (int i = 0; i < 20; i++)
                {
                    Radio current = FindBluetoothRadio();
                    if (current != null && current.State == desired)
                    {
                        return new BluetoothActionResult
                        {
                            Success = true,
                            RadioEnabled = enable,
                            Message = enable ? "Bluetooth turned on." : "Bluetooth turned off."
                        };
                    }
                    Thread.Sleep(120);
                }

                bool nowOn = btRadio.State == RadioState.On;
                return new BluetoothActionResult
                {
                    Success = (result == RadioAccessStatus.Allowed) || (nowOn == enable),
                    RadioEnabled = nowOn,
                    Message = nowOn == enable
                        ? (enable ? "Bluetooth turned on." : "Bluetooth turned off.")
                        : "Could not change Bluetooth radio state (" + result + ")."
                };
            }
            catch (Exception ex)
            {
                return new BluetoothActionResult
                {
                    Success = false,
                    Message = ex.Message
                };
            }
        }

        public static BluetoothActionResult ConnectDevice(BluetoothDeviceItem device)
        {
            return RunOnMta(delegate()
            {
                return ConnectDeviceCore(device);
            });
        }

        private static BluetoothActionResult ConnectDeviceCore(BluetoothDeviceItem device)
        {
            if (device == null)
            {
                return new BluetoothActionResult { Success = false, Message = "No device selected." };
            }

            try
            {
                Radio btRadio = FindBluetoothRadio();
                if (btRadio == null)
                {
                    return new BluetoothActionResult { Success = false, Message = "No Bluetooth adapter detected." };
                }

                if (btRadio.State != RadioState.On)
                {
                    BluetoothActionResult wake = SetRadioEnabled(true);
                    if (!wake.Success && !wake.RadioEnabled)
                    {
                        return new BluetoothActionResult
                        {
                            Success = false,
                            RadioEnabled = false,
                            IsConnected = false,
                            Message = wake.Message
                        };
                    }
                    Thread.Sleep(750);
                }

                bool sentSignal = false;

                // 1. Trigger CoreAudio KSPROPSETID_BtAudio KSPROPERTY_ONESHOT_RECONNECT (connects A2DP/HFP earbuds immediately)
                if (TriggerAudioEndpointPowerAction(device.Name, device.AddressHex, true))
                {
                    sentSignal = true;
                }

                // 2. Also ensure Bluetooth service profiles (AudioSink/Handsfree/HID) are enabled via BluetoothApis
                if (device.AddressUlong != 0)
                {
                    if (SetWin32ServiceStates(device.AddressUlong, device.CategoryKey, true))
                    {
                        sentSignal = true;
                    }
                }

                // Wait for real connection confirmation (AirPods / earbuds wake takes ~0.5 - 3.0s)
                for (int i = 0; i < 18; i++)
                {
                    Thread.Sleep(200);
                    if (CheckDeviceCurrentlyConnected(device))
                    {
                        return new BluetoothActionResult
                        {
                            Success = true,
                            RadioEnabled = true,
                            IsConnected = true,
                            Message = "Connected to " + device.Name
                        };
                    }
                }

                return new BluetoothActionResult
                {
                    Success = false,
                    RadioEnabled = true,
                    IsConnected = false,
                    Message = sentSignal
                        ? ("Could not reach " + device.Name + ". Make sure it is powered on and nearby.")
                        : ("No connectable endpoint found for " + device.Name + ". Open Windows Bluetooth to pair.")
                };
            }
            catch (Exception ex)
            {
                return new BluetoothActionResult
                {
                    Success = false,
                    RadioEnabled = true,
                    Message = ex.Message
                };
            }
        }

        public static BluetoothActionResult DisconnectDevice(BluetoothDeviceItem device)
        {
            return RunOnMta(delegate()
            {
                return DisconnectDeviceCore(device);
            });
        }

        private static BluetoothActionResult DisconnectDeviceCore(BluetoothDeviceItem device)
        {
            if (device == null)
            {
                return new BluetoothActionResult { Success = false, Message = "No device selected." };
            }

            try
            {
                // 1. Trigger CoreAudio KSPROPSETID_BtAudio KSPROPERTY_ONESHOT_DISCONNECT
                TriggerAudioEndpointPowerAction(device.Name, device.AddressHex, false);

                // 2. Disable active Win32 Bluetooth audio/HID service links if needed
                if (device.AddressUlong != 0)
                {
                    SetWin32ServiceStates(device.AddressUlong, device.CategoryKey, false);
                }

                for (int i = 0; i < 12; i++)
                {
                    Thread.Sleep(180);
                    if (!CheckDeviceCurrentlyConnected(device))
                    {
                        return new BluetoothActionResult
                        {
                            Success = true,
                            RadioEnabled = true,
                            IsConnected = false,
                            Message = "Disconnected " + device.Name
                        };
                    }
                }

                return new BluetoothActionResult
                {
                    Success = !CheckDeviceCurrentlyConnected(device),
                    RadioEnabled = true,
                    IsConnected = CheckDeviceCurrentlyConnected(device),
                    Message = "Disconnect signal sent to " + device.Name + "."
                };
            }
            catch (Exception ex)
            {
                return new BluetoothActionResult
                {
                    Success = false,
                    RadioEnabled = true,
                    IsConnected = device.IsConnected,
                    Message = ex.Message
                };
            }
        }

        public static string ExtractMacHex(string idOrAddress)
        {
            if (string.IsNullOrWhiteSpace(idOrAddress)) return string.Empty;

            // Format: "Bluetooth#Bluetooth34:e6:ad:bc:e3:3b-34:09:c9:d2:11:42"
            string s = idOrAddress.Trim();
            int dashIdx = s.LastIndexOf('-');
            if (dashIdx >= 0 && dashIdx + 1 < s.Length)
            {
                s = s.Substring(dashIdx + 1);
            }

            StringBuilder hex = new StringBuilder(12);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if ((ch >= '0' && ch <= '9') ||
                    (ch >= 'a' && ch <= 'f') ||
                    (ch >= 'A' && ch <= 'F'))
                {
                    hex.Append(char.ToUpperInvariant(ch));
                }
            }

            string raw = hex.ToString();
            if (raw.Length >= 12)
            {
                return raw.Substring(raw.Length - 12, 12);
            }
            return string.Empty;
        }

        public static ulong ParseMacUlong(string macHex)
        {
            if (string.IsNullOrWhiteSpace(macHex) || macHex.Length != 12) return 0;
            ulong val;
            return ulong.TryParse(macHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val) ? val : 0;
        }

        public static string InferDeviceCategoryKey(string name, uint classOfDevice, bool hasAudioEndpoint)
        {
            string n = name ?? string.Empty;
            if (ContainsAny(n, "airpod", "earbud", "buds", "r50i", "soundcore", "headphone", "earphone", "headset", "wh-1000", "wf-1000", "beats", "jabra", "freebuds", "galaxy buds"))
            {
                return "audio";
            }
            if (ContainsAny(n, "speaker", "soundbar", "flip", "charge", "boombox", "bose", "marshall"))
            {
                return "speaker";
            }
            if (ContainsAny(n, "mouse", "mx master", "trackpad"))
            {
                return "mouse";
            }
            if (ContainsAny(n, "keyboard", "keychron"))
            {
                return "keyboard";
            }
            if (ContainsAny(n, "iphone", "galaxy", "pixel", "phone"))
            {
                return "phone";
            }

            if (classOfDevice != 0)
            {
                uint major = (classOfDevice >> 8) & 0x1F;
                if (major == 0x04) // Audio/Video
                {
                    uint minor = (classOfDevice >> 2) & 0x3F;
                    return (minor == 0x05 || minor == 0x08 || minor == 0x09) ? "speaker" : "audio";
                }
                if (major == 0x05) // Peripheral
                {
                    uint sub = (classOfDevice >> 6) & 0x03;
                    if (sub == 0x01) return "keyboard";
                    if (sub == 0x02) return "mouse";
                }
                if (major == 0x02) return "phone";
            }

            return hasAudioEndpoint ? "audio" : "bluetooth";
        }

        private static string FormatCategoryLabel(string catKey)
        {
            if (catKey == "audio") return "Earbuds / Headphones";
            if (catKey == "speaker") return "Wireless Speaker";
            if (catKey == "mouse") return "Bluetooth Mouse";
            if (catKey == "keyboard") return "Bluetooth Keyboard";
            if (catKey == "phone") return "Phone";
            return "Bluetooth Device";
        }

        private static bool ContainsAny(string text, params string[] needles)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < needles.Length; i++)
            {
                if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static bool IsAnyNameMatch(HashSet<string> endpoints, string deviceName)
        {
            if (endpoints == null || endpoints.Count == 0 || string.IsNullOrWhiteSpace(deviceName)) return false;
            foreach (string ep in endpoints)
            {
                if (!string.IsNullOrEmpty(ep) && ep.IndexOf(deviceName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static Radio FindBluetoothRadio()
        {
            IReadOnlyList<Radio> radios = AwaitWinRtOp(Radio.GetRadiosAsync(), 4000);
            if (radios == null) return null;
            for (int i = 0; i < radios.Count; i++)
            {
                if (radios[i].Kind == RadioKind.Bluetooth)
                {
                    return radios[i];
                }
            }
            return null;
        }

        private sealed class AepBtInfo
        {
            public string Id;
            public string Name;
            public string AddressHex;
            public bool IsConnected;
        }

        private sealed class Win32BtInfo
        {
            public string Name;
            public ulong Address;
            public uint ClassOfDevice;
            public bool Connected;
        }

        private static List<AepBtInfo> EnumeratePairedAepDevices()
        {
            List<AepBtInfo> items = new List<AepBtInfo>();
            string[] selectors = new string[]
            {
                BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)
            };

            List<string> props = new List<string>();
            props.Add("System.Devices.Aep.IsConnected");
            props.Add("System.Devices.Aep.DeviceAddress");

            for (int s = 0; s < selectors.Length; s++)
            {
                string sel = selectors[s];
                if (string.IsNullOrEmpty(sel)) continue;

                DeviceInformationCollection col = AwaitWinRtOp(DeviceInformation.FindAllAsync(sel, props), 3000);
                if (col == null) continue;

                for (int i = 0; i < col.Count; i++)
                {
                    DeviceInformation d = col[i];
                    bool conn = false;
                    object connObj;
                    if (d.Properties != null && d.Properties.TryGetValue("System.Devices.Aep.IsConnected", out connObj) && connObj is bool)
                    {
                        conn = (bool)connObj;
                    }

                    string rawAddr = string.Empty;
                    object addrObj;
                    if (d.Properties != null && d.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out addrObj) && addrObj != null)
                    {
                        rawAddr = addrObj.ToString();
                    }

                    string mac = ExtractMacHex(!string.IsNullOrEmpty(rawAddr) ? rawAddr : d.Id);
                    items.Add(new AepBtInfo
                    {
                        Id = d.Id,
                        Name = d.Name,
                        AddressHex = mac,
                        IsConnected = conn
                    });
                }
            }

            return items;
        }

        private static Dictionary<string, Win32BtInfo> EnumerateWin32Devices()
        {
            Dictionary<string, Win32BtInfo> dict = new Dictionary<string, Win32BtInfo>(StringComparer.OrdinalIgnoreCase);

            BLUETOOTH_DEVICE_SEARCH_PARAMS sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS)),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnConnected = true,
                fReturnUnknown = false,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            };

            BLUETOOTH_DEVICE_INFO di = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO))
            };

            IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref di);
            if (hFind == IntPtr.Zero) return dict;

            try
            {
                do
                {
                    string mac = di.Address.ToString("X12", CultureInfo.InvariantCulture);
                    dict[mac] = new Win32BtInfo
                    {
                        Name = di.szName ?? string.Empty,
                        Address = di.Address,
                        ClassOfDevice = di.ulClassofDevice,
                        Connected = di.fConnected
                    };
                    di = new BLUETOOTH_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)) };
                }
                while (BluetoothFindNextDevice(hFind, ref di));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }

            return dict;
        }

        private static bool CheckDeviceCurrentlyConnected(BluetoothDeviceItem device)
        {
            if (device.AddressUlong != 0)
            {
                BLUETOOTH_DEVICE_INFO info = new BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)),
                    Address = device.AddressUlong
                };
                if (BluetoothGetDeviceInfo(IntPtr.Zero, ref info) == 0 && info.fConnected)
                {
                    return true;
                }
            }

            HashSet<string> activeEndpoints = GetActiveAudioFriendlyNames();
            if (IsAnyNameMatch(activeEndpoints, device.Name))
            {
                return true;
            }

            List<AepBtInfo> aeps = EnumeratePairedAepDevices();
            for (int i = 0; i < aeps.Count; i++)
            {
                if (string.Equals(aeps[i].AddressHex, device.AddressHex, StringComparison.OrdinalIgnoreCase) &&
                    aeps[i].IsConnected)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasKnownBluetoothAudioEndpoint(string deviceName, string addressHex)
        {
            if (string.IsNullOrWhiteSpace(deviceName) && string.IsNullOrWhiteSpace(addressHex)) return false;
            try
            {
                IMMDeviceEnumerator enumerator = CreateMmDeviceEnumerator();
                if (enumerator == null) return false;
                try
                {
                    IMMDeviceCollection col;
                    // DEVICE_STATE_ACTIVE (1) | DEVICE_STATE_UNPLUGGED (8) = 9
                    if (enumerator.EnumAudioEndpoints(0 /*eRender*/, 0x00000009u, out col) != 0 || col == null) return false;
                    uint count;
                    col.GetCount(out count);
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice dev;
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            string friendly = ReadEndpointFriendlyName(dev);
                            string instanceId = ReadEndpointInstanceId(dev);
                            bool nameMatch = !string.IsNullOrWhiteSpace(deviceName) &&
                                             !string.IsNullOrWhiteSpace(friendly) &&
                                             friendly.IndexOf(deviceName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
                            bool macMatch = !string.IsNullOrWhiteSpace(addressHex) &&
                                            !string.IsNullOrWhiteSpace(instanceId) &&
                                            instanceId.IndexOf(addressHex, StringComparison.OrdinalIgnoreCase) >= 0;
                            Marshal.ReleaseComObject(dev);
                            if (nameMatch || macMatch) return true;
                        }
                    }
                    Marshal.ReleaseComObject(col);
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            catch
            {
            }
            return false;
        }

        private static HashSet<string> GetActiveAudioFriendlyNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                IMMDeviceEnumerator enumerator = CreateMmDeviceEnumerator();
                if (enumerator == null) return names;
                try
                {
                    IMMDeviceCollection col;
                    if (enumerator.EnumAudioEndpoints(0 /*eRender*/, 0x00000001u /*ACTIVE*/, out col) == 0 && col != null)
                    {
                        uint count;
                        col.GetCount(out count);
                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice dev;
                            if (col.Item(i, out dev) == 0 && dev != null)
                            {
                                string fn = ReadEndpointFriendlyName(dev);
                                if (!string.IsNullOrEmpty(fn)) names.Add(fn);
                                Marshal.ReleaseComObject(dev);
                            }
                        }
                        Marshal.ReleaseComObject(col);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            catch
            {
            }
            return names;
        }

        private static bool TriggerAudioEndpointPowerAction(string deviceName, string addressHex, bool connect)
        {
            bool anyTriggered = false;
            try
            {
                IMMDeviceEnumerator enumerator = CreateMmDeviceEnumerator();
                if (enumerator == null) return false;
                try
                {
                    IMMDeviceCollection col;
                    uint stateMask = connect ? 0x00000009u /*ACTIVE | UNPLUGGED*/ : 0x00000001u /*ACTIVE*/;
                    if (enumerator.EnumAudioEndpoints(0 /*eRender*/, stateMask, out col) == 0 && col != null)
                    {
                        uint count;
                        col.GetCount(out count);
                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice dev;
                            if (col.Item(i, out dev) == 0 && dev != null)
                            {
                                try
                                {
                                    string friendly = ReadEndpointFriendlyName(dev);
                                    string instanceId = ReadEndpointInstanceId(dev);
                                    bool matchName = !string.IsNullOrWhiteSpace(deviceName) &&
                                                     !string.IsNullOrWhiteSpace(friendly) &&
                                                     friendly.IndexOf(deviceName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
                                    bool matchMac = !string.IsNullOrWhiteSpace(addressHex) &&
                                                    !string.IsNullOrWhiteSpace(instanceId) &&
                                                    instanceId.IndexOf(addressHex, StringComparison.OrdinalIgnoreCase) >= 0;
                                    bool isBtTransport = !string.IsNullOrEmpty(instanceId) &&
                                                         (instanceId.IndexOf("BTHENUM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                          instanceId.IndexOf("BTHHFENUM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                          instanceId.IndexOf("BTHLE", StringComparison.OrdinalIgnoreCase) >= 0);

                                    if ((matchName || matchMac) && (isBtTransport || matchMac))
                                    {
                                        if (SendKsBtAudioProperty(dev, connect))
                                        {
                                            anyTriggered = true;
                                        }
                                    }
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(dev);
                                }
                            }
                        }
                        Marshal.ReleaseComObject(col);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            catch
            {
            }
            return anyTriggered;
        }

        private static bool SendKsBtAudioProperty(IMMDevice dev, bool connect)
        {
            object topoObj;
            Guid iidTopo = IidDeviceTopology;
            if (dev.Activate(ref iidTopo, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out topoObj) != 0 || topoObj == null)
            {
                return false;
            }

            IDeviceTopology topo = topoObj as IDeviceTopology;
            if (topo == null) return false;
            try
            {
                IConnector conn0;
                if (topo.GetConnector(0, out conn0) != 0 || conn0 == null) return false;
                try
                {
                    IConnector peerConn;
                    if (conn0.GetConnectedTo(out peerConn) != 0 || peerConn == null) return false;
                    try
                    {
                        IPart part = peerConn as IPart;
                        if (part == null) return false;

                        object ksObj;
                        Guid iidKs = IidKsControl;
                        if (part.Activate(23 /*CLSCTX_ALL*/, ref iidKs, out ksObj) != 0 || ksObj == null)
                        {
                            return false;
                        }

                        IKsControl ks = ksObj as IKsControl;
                        if (ks == null) return false;
                        try
                        {
                            KSIDENTIFIER prop = new KSIDENTIFIER
                            {
                                Set = KsPropSetBtAudio,
                                Id = connect ? 0u : 1u, // 0 = ONESHOT_RECONNECT, 1 = ONESHOT_DISCONNECT
                                Flags = 1u              // KSPROPERTY_TYPE_GET
                            };
                            uint returned;
                            int hr = ks.KsProperty(ref prop, (uint)Marshal.SizeOf(typeof(KSIDENTIFIER)), IntPtr.Zero, 0, out returned);
                            return hr >= 0;
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(ksObj);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(peerConn);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(conn0);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(topoObj);
            }
        }

        private static bool SetWin32ServiceStates(ulong addressUlong, string categoryKey, bool enable)
        {
            if (addressUlong == 0) return false;
            BLUETOOTH_DEVICE_INFO info = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)),
                Address = addressUlong
            };
            if (BluetoothGetDeviceInfo(IntPtr.Zero, ref info) != 0) return false;

            bool anySuccess = false;
            uint flag = enable ? 1u : 0u;
            for (int i = 0; i < ConnectServiceGuids.Length; i++)
            {
                Guid svc = ConnectServiceGuids[i];
                uint res = BluetoothSetServiceState(IntPtr.Zero, ref info, ref svc, flag);
                if (res == 0) anySuccess = true;
            }
            return anySuccess;
        }

        private static Dictionary<string, int> ReadBluetoothBatteryLevels()
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // DEVPKEY_Device_BatteryLevel {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, pid 2 (used by Windows HFP Bluetooth battery)
                IntPtr devInfoSet = SetupDiGetClassDevs(IntPtr.Zero, "BTHENUM", IntPtr.Zero, 0x00000002u | 0x00000004u);
                if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1)) return map;

                try
                {
                    SP_DEVINFO_DATA devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                    uint idx = 0;
                    DEVPROPKEY batKey = new DEVPROPKEY
                    {
                        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
                        pid = 2
                    };
                    DEVPROPKEY addrKey = new DEVPROPKEY
                    {
                        fmtid = new Guid("A35996AB-11CF-4935-8B61-A6761081ECDF"),
                        pid = 12
                    };

                    while (SetupDiEnumDeviceInfo(devInfoSet, idx++, ref devData))
                    {
                        byte[] buf = new byte[4];
                        uint propType;
                        uint reqSize;
                        if (SetupDiGetDeviceProperty(devInfoSet, ref devData, ref batKey, out propType, buf, 4, out reqSize, 0) &&
                            reqSize >= 1)
                        {
                            int pct = buf[0];
                            if (pct >= 0 && pct <= 100)
                            {
                                string inst = ReadDevInstanceId(devInfoSet, ref devData);
                                string mac = ExtractMacFromPnpInstance(inst);

                                if (string.IsNullOrEmpty(mac))
                                {
                                    byte[] abuf = new byte[128];
                                    uint apType;
                                    uint aReq;
                                    if (SetupDiGetDeviceProperty(devInfoSet, ref devData, ref addrKey, out apType, abuf, (uint)abuf.Length, out aReq, 0) && aReq > 2)
                                    {
                                        string addrStr = Encoding.Unicode.GetString(abuf, 0, (int)aReq).TrimEnd('\0');
                                        mac = ExtractMacHex(addrStr);
                                    }
                                }

                                if (!string.IsNullOrEmpty(mac))
                                {
                                    map[mac] = pct;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(devInfoSet);
                }
            }
            catch
            {
            }
            return map;
        }

        private static string ExtractMacFromPnpInstance(string inst)
        {
            if (string.IsNullOrEmpty(inst)) return string.Empty;
            int idx = inst.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && idx + 16 <= inst.Length)
            {
                return ExtractMacHex(inst.Substring(idx + 4, 12));
            }
            return string.Empty;
        }

        private static string ReadDevInstanceId(IntPtr devInfoSet, ref SP_DEVINFO_DATA devData)
        {
            StringBuilder sb = new StringBuilder(512);
            uint req;
            if (SetupDiGetDeviceInstanceId(devInfoSet, ref devData, sb, (uint)sb.Capacity, out req))
            {
                return sb.ToString();
            }
            return string.Empty;
        }

        private static IMMDeviceEnumerator CreateMmDeviceEnumerator()
        {
            Type t = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
            return t != null ? Activator.CreateInstance(t) as IMMDeviceEnumerator : null;
        }

        private static string ReadEndpointFriendlyName(IMMDevice dev)
        {
            PROPERTYKEY pkey = new PROPERTYKEY
            {
                fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                pid = 14
            };
            return ReadEndpointStringProperty(dev, pkey);
        }

        private static string ReadEndpointInstanceId(IMMDevice dev)
        {
            PROPERTYKEY pkey = new PROPERTYKEY
            {
                fmtid = new Guid("B3F8FA53-0004-438E-9003-51A46E139BFC"),
                pid = 2
            };
            return ReadEndpointStringProperty(dev, pkey);
        }

        private static string ReadEndpointStringProperty(IMMDevice dev, PROPERTYKEY key)
        {
            IPropertyStore store = null;
            try
            {
                if (dev.OpenPropertyStore(0 /*STGM_READ*/, out store) != 0 || store == null) return string.Empty;
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) == 0)
                {
                    try
                    {
                        if (pv.vt == 31 && pv.ptr != IntPtr.Zero) // VT_LPWSTR
                        {
                            return Marshal.PtrToStringUni(pv.ptr) ?? string.Empty;
                        }
                    }
                    finally
                    {
                        PropVariantClear(ref pv);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
            }
            return string.Empty;
        }

        private static ImageSource GetDeviceCategoryIcon(string catKey, bool connected)
        {
            string cacheKey = (catKey ?? "bluetooth") + "_" + (connected ? "on" : "off");
            lock (_iconCache)
            {
                ImageSource cached;
                if (_iconCache.TryGetValue(cacheKey, out cached)) return cached;

                BitmapSource bmp = RenderDeviceCategoryIcon(catKey ?? "bluetooth", connected);
                _iconCache[cacheKey] = bmp;
                return bmp;
            }
        }

        private static BitmapSource RenderDeviceCategoryIcon(string catKey, bool connected)
        {
            const int size = 48;
            DrawingVisual dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                Color top = connected ? Color.FromRgb(42, 162, 240) : Color.FromRgb(44, 52, 66);
                Color bottom = connected ? Color.FromRgb(18, 92, 188) : Color.FromRgb(26, 30, 38);
                Color rim = connected ? Color.FromArgb(190, 189, 230, 252) : Color.FromArgb(95, 165, 182, 205);

                dc.DrawRoundedRectangle(
                    new LinearGradientBrush(top, bottom, 135),
                    new Pen(new SolidColorBrush(rim), 1.4),
                    new Rect(3, 3, 42, 42),
                    12,
                    12);

                Pen glyphPen = new Pen(Brushes.White, 2.1)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };

                if (catKey == "audio")
                {
                    // Sleek wireless earbuds silhouette
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(13, 15, 7, 9), 3.5, 3.5);
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(17.5, 21, 3.2, 12), 1.6, 1.6);

                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(28, 15, 7, 9), 3.5, 3.5);
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(27.3, 21, 3.2, 12), 1.6, 1.6);
                }
                else if (catKey == "speaker")
                {
                    dc.DrawRoundedRectangle(null, glyphPen, new Rect(16, 11, 16, 26), 4, 4);
                    dc.DrawEllipse(Brushes.White, null, new Point(24, 18), 2.3, 2.3);
                    dc.DrawEllipse(null, glyphPen, new Point(24, 28), 4.2, 4.2);
                }
                else if (catKey == "mouse")
                {
                    dc.DrawRoundedRectangle(null, glyphPen, new Rect(16, 11, 16, 26), 8, 8);
                    dc.DrawLine(glyphPen, new Point(24, 15), new Point(24, 20));
                }
                else if (catKey == "keyboard")
                {
                    dc.DrawRoundedRectangle(null, glyphPen, new Rect(10, 16, 28, 16), 3, 3);
                    dc.DrawRectangle(Brushes.White, null, new Rect(14, 20, 4, 3));
                    dc.DrawRectangle(Brushes.White, null, new Rect(22, 20, 4, 3));
                    dc.DrawRectangle(Brushes.White, null, new Rect(30, 20, 4, 3));
                    dc.DrawRectangle(Brushes.White, null, new Rect(16, 26, 16, 2.5));
                }
                else if (catKey == "phone")
                {
                    dc.DrawRoundedRectangle(null, glyphPen, new Rect(17, 11, 14, 26), 3, 3);
                    dc.DrawEllipse(Brushes.White, null, new Point(24, 32), 1.5, 1.5);
                }
                else
                {
                    StreamGeometry rune = new StreamGeometry();
                    using (StreamGeometryContext g = rune.Open())
                    {
                        g.BeginFigure(new Point(18, 18), false, false);
                        g.LineTo(new Point(30, 29), true, false);
                        g.LineTo(new Point(24, 35), true, false);
                        g.LineTo(new Point(24, 13), true, false);
                        g.LineTo(new Point(30, 19), true, false);
                        g.LineTo(new Point(18, 30), true, false);
                    }
                    dc.DrawGeometry(null, glyphPen, rune);
                }
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        private static T RunOnMta<T>(Func<T> action)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
            {
                return action();
            }

            T result = default(T);
            Exception error = null;
            Thread mta = new Thread(delegate()
            {
                try
                {
                    result = action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            mta.IsBackground = true;
            mta.SetApartmentState(ApartmentState.MTA);
            mta.Start();
            mta.Join();
            if (error != null) throw error;
            return result;
        }

        private static T AwaitWinRtOp<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            if (op == null) return default(T);
            ManualResetEventSlim done = new ManualResetEventSlim(false);
            Exception err = null;
            op.Completed = delegate(IAsyncOperation<T> info, AsyncStatus status)
            {
                if (status == AsyncStatus.Error && info.ErrorCode != null)
                {
                    err = info.ErrorCode;
                }
                done.Set();
            };
            if (op.Status != AsyncStatus.Started)
            {
                done.Set();
            }
            bool completed = done.Wait(timeoutMs);
            if (!completed || op.Status == AsyncStatus.Started)
            {
                try { op.Cancel(); } catch { }
                return default(T);
            }
            if (err != null) throw err;
            return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
        }

        #region Win32 Bluetooth, SetupAPI & CoreAudio Interop

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr ptr;
            public IntPtr ptr2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KSIDENTIFIER
        {
            public Guid Set;
            public uint Id;
            public uint Flags;
        }

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS sp, ref BLUETOOTH_DEVICE_INFO di);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO di);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern uint BluetoothGetDeviceInfo(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref Guid pGuidService, uint dwServiceFlags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, ref DEVPROPKEY PropertyKey, out uint PropertyType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize, uint Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, uint DeviceInstanceIdSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
        private interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint pCount);
            [PreserveSig] int GetConnector(uint nIndex, out IConnector ppConnector);
            [PreserveSig] int GetSubunitCount(out uint pCount);
            [PreserveSig] int GetSubunit(uint nIndex, out IntPtr ppSubunit);
            [PreserveSig] int GetPartById(uint nId, out IPart ppPart);
            [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
            [PreserveSig] int GetSignalPath(IPart pIPartFrom, IPart pIPartTo, [MarshalAs(UnmanagedType.Bool)] bool bRejectMixedPaths, out IntPtr ppParts);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
        private interface IConnector
        {
            [PreserveSig] int GetType(out int pType);
            [PreserveSig] int GetDataFlow(out int pFlow);
            [PreserveSig] int ConnectTo(IConnector pConnectTo);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool pbConnected);
            [PreserveSig] int GetConnectedTo(out IConnector ppConTo);
            [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrConnectorId);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9")]
        private interface IPart
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrName);
            [PreserveSig] int GetLocalId(out uint pnId);
            [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrGlobalId);
            [PreserveSig] int GetPartType(out int pPartType);
            [PreserveSig] int GetSubType(out Guid pSubType);
            [PreserveSig] int GetControlInterfaceCount(out uint pCount);
            [PreserveSig] int GetControlInterface(uint nIndex, out IntPtr ppInterfaceDesc);
            [PreserveSig] int EnumPartsIncoming(out IntPtr ppParts);
            [PreserveSig] int EnumPartsOutgoing(out IntPtr ppParts);
            [PreserveSig] int GetTopologyObject(out IDeviceTopology ppTopology);
            [PreserveSig] int Activate(uint dwClsCtx, ref Guid refiid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("28F54685-06FD-11D2-B27A-00A0C9223196")]
        private interface IKsControl
        {
            [PreserveSig] int KsProperty(ref KSIDENTIFIER Property, uint PropertyLength, IntPtr PropertyData, uint DataLength, out uint BytesReturned);
            [PreserveSig] int KsMethod(ref KSIDENTIFIER Method, uint MethodLength, IntPtr MethodData, uint DataLength, out uint BytesReturned);
            [PreserveSig] int KsEvent(ref KSIDENTIFIER Event, uint EventLength, IntPtr EventData, uint DataLength, out uint BytesReturned);
        }

        #endregion
    }
}
