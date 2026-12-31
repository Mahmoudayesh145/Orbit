using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml;
using OrbitLauncher.Models;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Persists launcher configuration atomically as JSON and caches extracted PNG icons
    /// under %LocalAppData%\OrbitLauncher.
    /// </summary>
    public class ConfigStore
    {
        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly string _iconsDir;
        private readonly object _ioLock = new object();

        public ConfigStore()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitLauncher"))
        {
        }

        public ConfigStore(string baseDirectory)
        {
            _baseDir = baseDirectory;
            _configPath = Path.Combine(_baseDir, "config.json");
            _iconsDir = Path.Combine(_baseDir, "icons");
        }

        public string BaseDirectory { get { return _baseDir; } }
        public string ConfigFilePath { get { return _configPath; } }
        public string IconsDirectory { get { return _iconsDir; } }

        public LauncherConfig Load()
        {
            lock (_ioLock)
            {
                EnsureDirectories();

                if (!File.Exists(_configPath))
                {
                    return new LauncherConfig();
                }

                try
                {
                    string jsonText;
                    using (FileStream fs = new FileStream(_configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        jsonText = reader.ReadToEnd();
                    }

                    if (!string.IsNullOrEmpty(jsonText) && jsonText[0] == '\uFEFF')
                    {
                        jsonText = jsonText.Substring(1);
                    }

                    byte[] utf8NoBom = new UTF8Encoding(false).GetBytes(jsonText);
                    using (MemoryStream ms = new MemoryStream(utf8NoBom))
                    {
                        DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(LauncherConfig));
                        LauncherConfig loaded = serializer.ReadObject(ms) as LauncherConfig;
                        if (loaded == null)
                        {
                            loaded = new LauncherConfig();
                        }
                        NormalizeConfig(loaded);
                        return loaded;
                    }
                }
                catch
                {
                    // Preserve corrupt file for diagnostics instead of silently losing user data.
                    try
                    {
                        string backup = _configPath + ".corrupt_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        File.Copy(_configPath, backup, true);
                    }
                    catch
                    {
                    }
                    return new LauncherConfig();
                }
            }
        }

        public void Save(LauncherConfig config)
        {
            if (config == null) return;

            lock (_ioLock)
            {
                EnsureDirectories();
                NormalizeConfig(config);

                string tempPath = _configPath + ".tmp";
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, false, true, "  "))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(LauncherConfig));
                    serializer.WriteObject(writer, config);
                    writer.Flush();
                }

                if (File.Exists(_configPath))
                {
                    try
                    {
                        File.Replace(tempPath, _configPath, null);
                    }
                    catch
                    {
                        File.Copy(tempPath, _configPath, true);
                        File.Delete(tempPath);
                    }
                }
                else
                {
                    File.Move(tempPath, _configPath);
                }
            }
        }

        public string SaveIcon(string appId, BitmapSource icon)
        {
            if (string.IsNullOrWhiteSpace(appId) || icon == null)
            {
                return string.Empty;
            }

            lock (_ioLock)
            {
                EnsureDirectories();
                string fileName = appId + ".png";
                string fullPath = Path.Combine(_iconsDir, fileName);

                PngBitmapEncoder encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(icon));

                using (FileStream fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    encoder.Save(fs);
                }

                return fileName;
            }
        }

        public BitmapSource LoadIcon(string iconFileName)
        {
            if (string.IsNullOrWhiteSpace(iconFileName))
            {
                return null;
            }

            string fullPath = Path.Combine(_iconsDir, iconFileName);
            if (!File.Exists(fullPath))
            {
                return null;
            }

            try
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public void DeleteIcon(string iconFileName)
        {
            if (string.IsNullOrWhiteSpace(iconFileName)) return;

            lock (_ioLock)
            {
                try
                {
                    string fullPath = Path.Combine(_iconsDir, iconFileName);
                    if (File.Exists(fullPath))
                    {
                        File.Delete(fullPath);
                    }
                }
                catch
                {
                }
            }
        }

        private void EnsureDirectories()
        {
            if (!Directory.Exists(_baseDir))
            {
                Directory.CreateDirectory(_baseDir);
            }
            if (!Directory.Exists(_iconsDir))
            {
                Directory.CreateDirectory(_iconsDir);
            }
        }

        private static void NormalizeConfig(LauncherConfig config)
        {
            if (config.Categories == null) config.Categories = new List<string>();
            if (config.Apps == null) config.Apps = new List<AppEntry>();
            if (string.IsNullOrWhiteSpace(config.ActiveCategory)) config.ActiveCategory = "All";

            for (int i = 0; i < config.Apps.Count; i++)
            {
                if (config.Apps[i] != null)
                {
                    if (string.IsNullOrWhiteSpace(config.Apps[i].Id))
                    {
                        config.Apps[i].Id = Guid.NewGuid().ToString("N");
                    }
                    config.Apps[i].Order = i;
                }
            }
        }
    }
}
