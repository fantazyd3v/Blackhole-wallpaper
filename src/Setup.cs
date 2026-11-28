using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Black Hole ASCII Wallpaper Setup")]
[assembly: AssemblyDescription("Установка живых ASCII-обоев в темы Windows")]
[assembly: AssemblyVersion("1.0.1.0")]

internal static class Setup
{
    internal const string Name = "Black Hole ASCII Wallpaper";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes";
    private const string PersonalizeKey = ThemeKey + @"\Personalize";
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string WallpaperFit = "6";
    private const string PreviewName = "Desktop preview.png";
    private const byte Workstation = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowsVersion
    {
        public uint Size, Major, Minor, Build, Platform;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string ServicePack;
        public ushort ServicePackMajor, ServicePackMinor, SuiteMask;
        public byte ProductType, Reserved;
    }

    private static string Text(string en, string ru)
    {
        return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? ru : en;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--self-test")
        {
            try { SelfTest(args[1]); return 0; }
            catch (Exception ex) { File.WriteAllText(args[1], ex.ToString()); return 1; }
        }

        Application.EnableVisualStyles();
        using (var mutex = new Mutex(false, @"Local\BlackHoleAsciiWallpaper.LiveSetup"))
        {
            bool entered;
            try { entered = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { entered = true; }
            if (!entered)
            {
                MessageBox.Show(Text("The installer is already open.", "Установщик уже открыт."), Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            try
            {
                WindowsVersion version = ReadWindowsVersion();
                if (!SupportsWindows(version.Major, version.Build, version.ProductType))
                    throw new InvalidOperationException(string.Format(Text(
                        "This wallpaper requires Windows 10 21H2 or 22H2, or Windows 11 22H2 or later.\n\nDetected Windows {0}.{1}, build {2}, product type {3}.",
                        "Для этих обоев нужна Windows 10 21H2 или 22H2 либо Windows 11 22H2 и новее.\n\nОбнаружена Windows {0}.{1}, сборка {2}, тип системы {3}."),
                        version.Major, version.Minor, version.Build, version.ProductType));
                if (MessageBox.Show(Text("Install and apply Black Hole ASCII Wallpaper?\n\nThe live wallpaper renderer will start when you sign in to Windows.",
                    "Установить и сразу применить тему Black Hole ASCII Wallpaper?\n\nПри входе в Windows будет запускаться рендерер живых обоев."),
                    Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 0;
                Install();
                MessageBox.Show(Text("The theme has been installed and applied.\n\nFind it in Settings → Personalization → Themes.",
                    "Тема установлена и применена.\n\nЕё можно выбрать в разделе «Параметры → Персонализация → Темы»."),
                    Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(Text("Installation could not finish.\n\n", "Установка не завершилась.\n\n") + ex.Message,
                    Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static WindowsVersion ReadWindowsVersion()
    {
        var version = new WindowsVersion { Size = (uint)Marshal.SizeOf(typeof(WindowsVersion)) };
        int status = RtlGetVersion(ref version);
        if (status != 0)
            throw new InvalidOperationException(string.Format(Text(
                "Could not read the Windows version (0x{0:X8}).",
                "Не удалось определить версию Windows (0x{0:X8})."), status));
        return version;
    }

    private static bool SupportsWindows(uint major, uint build, byte productType)
    {
        return major >= 10 && productType == Workstation && (build == 19044 || build == 19045 || build >= 22621);
    }

    private static void Install()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string app = Path.Combine(local, Name);
        string themes = Path.Combine(local, @"Microsoft\Windows\Themes");
        string theme = Path.Combine(themes, Name + ".theme");
        string renderer = Path.Combine(app, Name + ".exe");
        string preview = Path.Combine(app, PreviewName);
        string command = "\"" + renderer + "\" --desktop";
        string oldTheme = (string)Registry.GetValue(@"HKEY_CURRENT_USER\" + ThemeKey, "CurrentTheme", null);
        string oldWallpaper = (string)Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "Wallpaper", null);
        object oldStyle = Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "WallpaperStyle", null);
        object oldTile = Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "TileWallpaper", null);
        object oldRun = Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, Name, null);
        var changes = new List<FileChange>();
        bool restartOldRenderer = false, applied = false, startupChanged = false;
        IThemeCatalog activeCatalog = null;
        int previousIndex = -1;
        try
        {
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(themes);
            byte[] executable = Resource("Renderer.exe");
            restartOldRenderer = !SameBytes(renderer, executable) && StopRenderer(renderer);
            Save(changes, renderer, executable);
            Save(changes, preview, Resource("Preview.png"));
            ThemeStyle style = ThemeStyle.Read(oldTheme);
            Save(changes, theme, BuildTheme(preview, style));

            activeCatalog = TryOpenCatalog();
            int target = -1;
            if (activeCatalog != null)
            {
                try
                {
                    previousIndex = FindCatalogEntry(activeCatalog, oldTheme);
                    target = FindTheme(activeCatalog, Name);
                }
                catch (COMException) { }
            }

            applied = true;
            Registry.SetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "WallpaperStyle", WallpaperFit);
            Registry.SetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "TileWallpaper", "0");
            ApplyTheme(activeCatalog, target, theme, preview);

            startupChanged = true;
            Registry.SetValue(@"HKEY_CURRENT_USER\" + RunKey, Name, command, RegistryValueKind.String);
            StartRenderer(renderer);
        }
        catch (Exception error)
        {
            Exception rollback = null;
            try
            {
                if (startupChanged) RestoreRegistry(RunKey, Name, oldRun);
                if (applied)
                {
                    RestoreRegistry(DesktopKey, "WallpaperStyle", oldStyle);
                    RestoreRegistry(DesktopKey, "TileWallpaper", oldTile);
                    if (oldWallpaper != null) SetWallpaper(oldWallpaper);
                    if (previousIndex >= 0) activeCatalog.SetCurrentTheme(IntPtr.Zero, previousIndex, 1, 0x13e, 4);
                    if (oldTheme != null) RestoreRegistry(ThemeKey, "CurrentTheme", oldTheme);
                }
            }
            catch (Exception failure) { rollback = failure; }

            foreach (FileChange change in Enumerable.Reverse(changes))
            {
                try { change.Undo(); }
                catch (Exception failure) { if (rollback == null) rollback = failure; }
            }
            if (restartOldRenderer && File.Exists(renderer))
            {
                try { StartRenderer(renderer); }
                catch (Exception failure) { if (rollback == null) rollback = failure; }
            }
            if (rollback != null) throw new InvalidOperationException(
                error.Message + "\n\nНе все предыдущие настройки удалось восстановить. " + rollback.Message, error);
            throw;
        }
        finally
        {
            if (activeCatalog != null) Marshal.ReleaseComObject(activeCatalog);
        }
    }

    private static void ApplyTheme(IThemeCatalog catalog, int target, string theme, string preview)
    {
        if (catalog != null && target >= 0)
        {
            try
            {
                catalog.SetCurrentTheme(IntPtr.Zero, target, 1, 0x13e, 4);
                if (WaitForTheme(theme, preview, 12)) return;
            }
            catch (COMException) { }
        }

        // Use Windows' registered theme-file action if Explorer's catalog is unavailable.
        using (Process.Start(new ProcessStartInfo(theme) { UseShellExecute = true })) { }
        if (!WaitForTheme(theme, preview, 40))
            throw new InvalidOperationException(Text("Windows did not activate the wallpaper theme.",
                "Windows не применила тему обоев."));
    }

    private static bool WaitForTheme(string theme, string preview, int attempts)
    {
        int stable = 0;
        bool refreshedWallpaper = false;
        for (int i = 0; i < attempts; i++)
        {
            string selected = Registry.GetValue(@"HKEY_CURRENT_USER\" + ThemeKey, "CurrentTheme", "") as string;
            string wallpaper = Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "Wallpaper", "") as string;
            if (IsWallpaperTheme(selected, wallpaper, theme, preview))
            {
                if (++stable == 5) return true;
            }
            else
            {
                stable = 0;
                // Windows can select the theme while leaving the previous wallpaper in place.
                if (SamePath(selected, theme) && !refreshedWallpaper)
                {
                    SetWallpaper(preview);
                    refreshedWallpaper = true;
                }
            }
            if (i + 1 < attempts) Thread.Sleep(100);
        }
        return false;
    }

    private static bool IsWallpaperTheme(string selected, string wallpaper, string theme, string preview)
    {
        return SamePath(wallpaper, preview) &&
            (SamePath(selected, theme) || SamePath(Path.GetFileName(selected), "Custom.theme"));
    }

    private static int FindCatalogEntry(IThemeCatalog catalog, string previousTheme)
    {
        string name = ReadThemeValue(previousTheme, "Theme", "DisplayName");
        if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("@", StringComparison.Ordinal))
        {
            int found = FindTheme(catalog, name);
            if (found >= 0) return found;
        }
        int index;
        catalog.GetCurrentTheme(out index);
        return index;
    }

    private static void StartRenderer(string path)
    {
        if (FindRenderer(path, false)) return;
        using (Process process = Process.Start(new ProcessStartInfo(path, "--desktop")
        {
            WorkingDirectory = Path.GetDirectoryName(path),
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
            CreateNoWindow = true
        }))
        {
            if (process == null || process.WaitForExit(1000) && !FindRenderer(path, false))
                throw new InvalidOperationException("Не удалось запустить отрисовку живых обоев.");
        }
    }

    private static bool StopRenderer(string path) { return FindRenderer(path, true); }

    private static bool FindRenderer(string path, bool stop)
    {
        bool found = false;
        foreach (Process candidate in Process.GetProcessesByName(Name))
        {
            using (candidate)
            {
                try
                {
                    if (!SamePath(candidate.MainModule.FileName, path)) continue;
                    found = true;
                    if (stop)
                    {
                        if (!candidate.HasExited) candidate.Kill();
                        if (!candidate.WaitForExit(4000))
                            throw new TimeoutException("Закрытие старого рендерера заняло слишком много времени.");
                    }
                }
                catch (System.ComponentModel.Win32Exception) { if (found && stop) throw; }
            }
        }
        return found;
    }

    private static void SetWallpaper(string path)
    {
        if (!SystemParametersInfo(20, 0, path, 3))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private static bool SamePath(string a, string b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static void RestoreRegistry(string key, string name, object value)
    {
        using (RegistryKey entry = Registry.CurrentUser.CreateSubKey(key))
        {
            if (value == null) entry.DeleteValue(name, false);
            else entry.SetValue(name, value);
        }
    }

    private sealed class ThemeStyle
    {
        public string Accent, AppMode, SystemMode;
        public string[] Cursors = new string[0];
        public static ThemeStyle Read(string prior)
        {
            Func<string,string> mode = key => Convert.ToInt32(Registry.GetValue(
                @"HKEY_CURRENT_USER\" + PersonalizeKey, key, 0)) == 1 ? "Light" : "Dark";
            string accent = ReadThemeValue(prior, "VisualStyles", "ColorizationColor");
            if (string.IsNullOrEmpty(accent)) accent = "0XC40063B1";
            return new ThemeStyle
            {
                AppMode = mode("AppsUseLightTheme"),
                SystemMode = mode("SystemUsesLightTheme"),
                Accent = accent,
                Cursors = ReadCursorScheme()
            };
        }

        private static string[] ReadCursorScheme()
        {
            string[] names = {
                "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No",
                "SizeNS", "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person"
            };
            using (RegistryKey cursors = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors"))
            {
                if (cursors == null) return new string[0];
                var lines = new List<string> { @"[Control Panel\Cursors]" };
                foreach (string name in names)
                {
                    string value = cursors.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (value != null && value.IndexOfAny(new[] { '\r', '\n' }) < 0)
                        lines.Add(name + "=" + value);
                }
                lines.Add("");
                return lines.ToArray();
            }
        }
    }

    private static readonly Encoding ThemeEncoding = Encoding.Unicode;

    private static string ReadThemeValue(string config, string section, string key)
    {
        if (string.IsNullOrEmpty(config) || !File.Exists(config)) return null;
        var buffer = new StringBuilder(1500);
        GetPrivateProfileString(section, key, "", buffer, buffer.Capacity, config);
        return buffer.Length == 0 ? null : buffer.ToString();
    }

    private static byte[] BuildTheme(string preview, ThemeStyle style)
    {
        string[] lines = {
            "[Theme]",
            "DisplayName=" + Name,
            "ThemeId={01BE416D-48A5-45D9-AECE-EBF3736ED51C}",
            "",
            "[Control Panel\\Desktop]",
            "Wallpaper=" + preview,
            "TileWallpaper=0",
            "WallpaperStyle=" + WallpaperFit,
            "PicturePosition=3",
            "Pattern=",
            "MultimonBackgrounds=0",
            "",
            "[VisualStyles]",
            @"Path=%SystemRoot%\resources\themes\Aero\Aero.msstyles",
            "ColorStyle=NormalColor",
            "Size=NormalSize",
            "AutoColorization=0",
            "ColorizationColor=" + style.Accent,
            "SystemMode=" + style.SystemMode,
            "AppMode=" + style.AppMode,
            "VisualStyleVersion=10",
            "",
            "[MasterThemeSelector]",
            "MTSM=RJSPBS",
            ""
        };
        return ThemeEncoding.GetPreamble().Concat(ThemeEncoding.GetBytes(string.Join("\r\n", lines.Concat(style.Cursors).ToArray()))).ToArray();
    }

    private static byte[] Resource(string name)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (input == null) throw new InvalidOperationException("Ресурс установщика отсутствует: " + name);
            using (var stream = new MemoryStream()) { input.CopyTo(stream); return stream.ToArray(); }
        }
    }

    private static bool SameBytes(string path, byte[] bytes)
    {
        return File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes);
    }

    private static void Save(List<FileChange> changes, string path, byte[] data)
    {
        byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (original != null && original.SequenceEqual(data)) return;
        WriteAtomic(path, data);
        changes.Add(new FileChange { Path = path, Original = original });
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(stage, data);
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    private sealed class FileChange
    {
        public string Path;
        public byte[] Original;
        public void Undo()
        {
            if (Original != null) WriteAtomic(Path, Original);
            else File.Delete(Path);
        }
    }

    private static void SelfTest(string report)
    {
        WindowsVersion detected = ReadWindowsVersion();
        if (detected.Major == 0 || detected.Build == 0 || detected.ProductType < 1 || detected.ProductType > 3)
            throw new InvalidOperationException("The Windows version API returned invalid data.");
        if (!SupportsWindows(10, 19044, Workstation) || !SupportsWindows(10, 19045, Workstation)
            || !SupportsWindows(10, 22621, Workstation) || !SupportsWindows(10, 26200, Workstation)
            || SupportsWindows(10, 19043, Workstation)
            || SupportsWindows(10, 22000, Workstation) || SupportsWindows(10, 26100, 3))
            throw new InvalidOperationException("The Windows compatibility check failed.");
        if (!IsWallpaperTheme("wallpaper.theme", "preview.png", "wallpaper.theme", "preview.png")
            || !IsWallpaperTheme("Custom.theme", "preview.png", "wallpaper.theme", "preview.png")
            || IsWallpaperTheme("wallpaper.theme", "old.png", "wallpaper.theme", "preview.png")
            || IsWallpaperTheme("Custom.theme", "other.png", "wallpaper.theme", "preview.png")
            || IsWallpaperTheme("other.theme", "preview.png", "wallpaper.theme", "preview.png"))
            throw new InvalidOperationException("The theme selection check failed.");

        string dir = Path.GetDirectoryName(Path.GetFullPath(report));
        Directory.CreateDirectory(dir);
        string renderer = Path.Combine(dir, Name + ".exe");
        string preview = Path.Combine(dir, PreviewName);
        string theme = Path.Combine(dir, Name + ".theme");
        var changes = new List<FileChange>();
        Save(changes, renderer, Resource("Renderer.exe"));
        Save(changes, preview, Resource("Preview.png"));
        Save(changes, theme, BuildTheme(preview, new ThemeStyle
        {
            AppMode="Dark", SystemMode="Dark", Accent="0XC40063B1"
        }));
        if (ReadThemeValue(theme, "Theme", "DisplayName") != Name ||
            ReadThemeValue(theme, @"Control Panel\Desktop", "Wallpaper") != preview)
            throw new InvalidOperationException("Windows could not read the packaged theme.");
        using (Image decoded = Image.FromFile(preview))
            if (decoded.Width < 1600 || decoded.Height < 900)
                throw new InvalidOperationException("The theme image did not decode.");

        string frameA = Path.Combine(dir, "frame-a.png"), frameB = Path.Combine(dir, "frame-b.png");
        string frameLoop = Path.Combine(dir, "frame-loop.png");
        using (Process test = Process.Start(new ProcessStartInfo(renderer, "--snapshot 1280 720 0 \"" +
            frameA + "\" 2.1 \"" + frameB + "\" 20 \"" + frameLoop + "\"") { UseShellExecute=false, CreateNoWindow=true }))
        {
            if (test == null || !test.WaitForExit(12000) || test.ExitCode != 0)
                throw new InvalidOperationException("The bundled renderer did not run.");
        }
        if (File.ReadAllBytes(frameA).SequenceEqual(File.ReadAllBytes(frameB)))
            throw new InvalidOperationException("The live renderer yielded identical frames.");
        if (!File.ReadAllBytes(frameA).SequenceEqual(File.ReadAllBytes(frameLoop)))
            throw new InvalidOperationException("The first and last frame do not match.");
        foreach (FileChange change in Enumerable.Reverse(changes)) change.Undo();
        if (File.Exists(theme) || File.Exists(renderer) || File.Exists(preview))
            throw new InvalidOperationException("Test payload rollback failed.");
        File.WriteAllText(report, string.Format(
            "PASS: Windows version API detected {0}.{1}.{2}, product type {3}. Windows 10/11 build checks, theme selection, theme parsing, bundled preview, live frames, exact loop and file rollback verified.",
            detected.Major, detected.Minor, detected.Build, detected.ProductType));
    }

    private static IThemeCatalog TryOpenCatalog()
    {
        object instance;
        if (CoCreateInstance(new Guid("9324da94-50ec-4a14-a770-e90ca03e7c8f"),
            IntPtr.Zero, 0x17, typeof(IThemeCatalog).GUID, out instance) < 0 || instance == null) return null;

        var catalog = (IThemeCatalog)instance;
        try
        {
            catalog.Init(0);
            return catalog;
        }
        catch (COMException)
        {
            Marshal.ReleaseComObject(catalog);
            return null;
        }
    }

    private static int FindTheme(IThemeCatalog catalog, string displayName)
    {
        int count;
        catalog.GetThemeCount(out count);
        for (int i=0; i<count; i++)
        {
            IThemeInfo item;
            catalog.GetTheme(i, out item);
            try { if (string.Equals(item.DisplayName, displayName, StringComparison.Ordinal)) return i; }
            finally { Marshal.ReleaseComObject(item); }
        }
        return -1;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int RtlGetVersion(ref WindowsVersion version);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string file, uint flags);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    private static extern uint GetPrivateProfileString(string section, string key, string defaultValue,
        StringBuilder result, int size, string path);
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance([In, MarshalAs(UnmanagedType.LPStruct)] Guid id, IntPtr outer, uint context,
        [In, MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object value);
}

[Guid("26e4185f-0528-475f-acaf-abe89ba6017d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IThemeInfo { string DisplayName { get; } }

[Guid("c1e8c83e-845d-4d95-81db-e283fdffc000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IThemeCatalog
{
    void Init(int flags);
    void InitAsync(IntPtr window, int flags);
    void Refresh();
    void RefreshAsync(IntPtr window, int flags);
    void RefreshComplete();
    void GetThemeCount(out int count);
    void GetTheme(int index, out IThemeInfo theme);
    void IsThemeDisabled(int index, out int disabled);
    void GetCurrentTheme(out int index);
    void SetCurrentTheme(IntPtr parent, int index, int applyNow, int flags, int packFlags);
}

