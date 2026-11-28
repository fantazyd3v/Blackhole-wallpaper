using BlackHoleAscii;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class DesktopTheme : ApplicationContext
{
    private readonly System.Windows.Forms.Timer monitor = new System.Windows.Forms.Timer();
    private readonly Mutex desktopOwner = new Mutex(false, @"Local\AsciiLiveWallpaper.DesktopSurface");
    private readonly string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Microsoft\Windows\Themes\Black Hole ASCII Wallpaper.theme");
    private readonly string preview = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Desktop preview.png");
    private DesktopSurface surface;
    private bool ownsDesktop;
    private int nextPlacementCheck;

    public static void Run()
    {
        using (var instance = new Mutex(false, @"Local\BlackHoleAsciiWallpaper.DesktopTheme"))
        {
            if (!TryAcquire(instance)) return;
            try
            {
                using (var context = new DesktopTheme()) Application.Run(context);
            }
            finally { instance.ReleaseMutex(); }
        }
    }

    private DesktopTheme()
    {
        monitor.Interval = 250;
        monitor.Tick += delegate { Sync(); };
        monitor.Start();
        Sync();
    }

    private void Sync()
    {
        if (!IsSelected())
        {
            ReleaseSurface();
            return;
        }

        if (!ownsDesktop)
        {
            if (!TryAcquire(desktopOwner)) return;
            ownsDesktop = true;
        }

        int now = Environment.TickCount;
        if (surface != null)
        {
            if (unchecked(now - nextPlacementCheck) < 0) return;
            nextPlacementCheck = unchecked(now + 1000);
            if (surface.UpdatePlacement()) return;
        }
        if (surface != null) surface.Dispose();
        surface = null;
        if (IsSelected())
        {
            surface = DesktopSurface.Attach();
            nextPlacementCheck = unchecked(Environment.TickCount + 1000);
        }
        if (surface == null) ReleaseSurface();
    }

    private bool IsSelected()
    {
        string current = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes",
            "CurrentTheme", "") as string;
        string background = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop",
            "Wallpaper", "") as string;
        return string.Equals(preview, background, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(expected, current, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(current), "Custom.theme", StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private void ReleaseSurface()
    {
        try
        {
            if (surface != null) surface.Dispose();
        }
        finally
        {
            surface = null;
            if (ownsDesktop)
            {
                ownsDesktop = false;
                desktopOwner.ReleaseMutex();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            monitor.Dispose();
            try { ReleaseSurface(); }
            finally { desktopOwner.Dispose(); }
        }
        base.Dispose(disposing);
    }
}

internal sealed class DesktopSurface : NativeWindow, IDisposable
{
    private const uint NoActivate = 0x10, ShowSurface = 0x40;
    private const int ExtendedStyle = -20, NoRedirectionBitmap = 0x00200000;
    private const uint PreviousWindow = 3;
    private readonly IntPtr host, icons, wallpaper;
    private readonly bool raised;
    private readonly DesktopFrames scenes = new DesktopFrames();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer frames = new System.Windows.Forms.Timer();
    private Rectangle bounds;
    private IntPtr window;
    private bool desktopCovered;

    private DesktopSurface(IntPtr host, IntPtr icons, IntPtr wallpaper, bool raised)
    {
        this.host = host; this.icons = icons; this.wallpaper = wallpaper; this.raised = raised;
        frames.Interval = 40;
        frames.Tick += delegate {
            if (!desktopCovered && window != IntPtr.Zero)
                InvalidateRect(window, IntPtr.Zero, false);
        };
    }

    public static DesktopSurface Attach()
    {
        IntPtr program = FindWindow("Progman", null);
        if (program == IntPtr.Zero) return null;
        // Ask Explorer for a dedicated background surface.
        IntPtr ignored;
        SendMessageTimeout(program, 0x052c, new IntPtr(0xd), new IntPtr(1), 2, 240, out ignored);
        IntPtr icons = FindWindowEx(program, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr wallpaper = FindWindowEx(program, IntPtr.Zero, "WorkerW", null);
        bool raised = icons != IntPtr.Zero && (GetWindowLong(program, ExtendedStyle) & NoRedirectionBitmap) != 0;
        IntPtr host = program;
        if (!raised)
        {
            // Windows 10 keeps the wallpaper in a top-level WorkerW behind the icon host.
            wallpaper = FindLegacyWallpaper(program);
            if (wallpaper == IntPtr.Zero)
            {
                SendMessageTimeout(program, 0x052c, IntPtr.Zero, IntPtr.Zero, 2, 240, out ignored);
                wallpaper = FindLegacyWallpaper(program);
            }
            if (wallpaper == IntPtr.Zero) return null;
            host = wallpaper;
        }

        var surface = new DesktopSurface(host, icons, wallpaper, raised);
        IntPtr oldContext = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(host));
        try
        {
            surface.CreateHandle(new CreateParams
            {
            Caption = "Black Hole ASCII Wallpaper Desktop",
            Style = unchecked((int)0x80000000),
            ExStyle = 0x08000000 | 0x80 | 0x20 | (raised ? 0x80000 : 0),
            Width = 1,
            Height = 1
            });
        }
        catch (System.ComponentModel.Win32Exception failure)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "BlackHoleAsciiWallpaper-desktop-status.txt"), failure.ToString());
            surface.Dispose();
            return null;
        }
        finally { if (oldContext != IntPtr.Zero) SetThreadDpiAwarenessContext(oldContext); }
        surface.window = surface.Handle;
        SetWindowLong(surface.window, -16, 0x40000000);
        SetParent(surface.window, host);
        if (GetParent(surface.window) != host)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "BlackHoleAsciiWallpaper-desktop-status.txt"),
                "SetParent failed: " + Marshal.GetLastWin32Error());
            surface.Dispose();
            return null;
        }
        if (raised) SetLayeredWindowAttributes(surface.window, 0, 255, 2);
        if (!surface.UpdatePlacement())
        {
            surface.Dispose();
            return null;
        }
        return surface;
    }

    private static IntPtr FindLegacyWallpaper(IntPtr program)
    {
        uint explorerProcess;
        GetWindowThreadProcessId(program, out explorerProcess);
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr top, IntPtr unused)
        {
            uint process;
            GetWindowThreadProcessId(top, out process);
            if (process != explorerProcess || FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return true;

            IntPtr candidate = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            while (candidate != IntPtr.Zero)
            {
                GetWindowThreadProcessId(candidate, out process);
                if (process == explorerProcess && IsWindowVisible(candidate)
                    && FindWindowEx(candidate, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                {
                    found = candidate;
                    return false;
                }
                candidate = FindWindowEx(IntPtr.Zero, candidate, "WorkerW", null);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public bool UpdatePlacement()
    {
        if (window == IntPtr.Zero || !IsWindow(window) || !IsWindow(host)
            || (raised && !IsWindow(icons))) return false;
        Rectangle viewport;
        if (!GetClientRect(host, out viewport)) return false;
        if (viewport.Width < 100 || viewport.Height < 100) return false;
        if (bounds != viewport || (raised && GetWindow(window, PreviousWindow) != icons)
            || !IsWindowVisible(window))
        {
            bounds = viewport;
            if (!SetWindowPos(window, raised ? icons : IntPtr.Zero, 0, 0,
                viewport.Width, viewport.Height, NoActivate | ShowSurface))
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "BlackHoleAsciiWallpaper-desktop-status.txt"),
                    "SetWindowPos failed: " + Marshal.GetLastWin32Error());
                return false;
            }
        }

        Point origin = Point.Empty;
        if (!ClientToScreen(window, ref origin)) return false;

        IntPtr foreground = GetForegroundWindow();
        Rectangle cover = Rectangle.Empty;
        if (foreground != IntPtr.Zero && foreground != host && foreground != icons
            && foreground != wallpaper && foreground != window)
        {
            NativeRect front;
            if (GetWindowRect(foreground, out front))
                cover = Rectangle.FromLTRB(front.Left, front.Top, front.Right, front.Bottom);
        }
        Screen[] screens = Screen.AllScreens;
        desktopCovered = !scenes.UpdateLayout(viewport, origin,
            screens.Select(screen => screen.Bounds).ToArray(),
            screens.Select(screen => screen.WorkingArea).ToArray(), cover);
        frames.Enabled = !desktopCovered;
        if (!desktopCovered) InvalidateRect(window, IntPtr.Zero, false);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintData
    {
        public IntPtr Hdc;
        public int Erase;
        public NativeRect Dirty;
        public int Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Reserved;
    }

    protected override void WndProc(ref Message message)
    {
        switch (message.Msg)
        {
            case 0x84:
                message.Result = new IntPtr(-1);
                return;
            case 0x14:
                message.Result = new IntPtr(1);
                return;
            case 0x317:
            case 0x318:
                PaintScene(message.WParam);
                return;
            case 0xf:
                PaintData paint;
                IntPtr dc = BeginPaint(message.HWnd, out paint);
                try
                {
                    PaintScene(dc);
                }
                finally { EndPaint(message.HWnd, ref paint); }
                return;
        }
        base.WndProc(ref message);
    }

    private void PaintScene(IntPtr dc)
    {
        if (dc == IntPtr.Zero || bounds.Width < 2 || bounds.Height < 2) return;
        using (var graphics = Graphics.FromHdc(dc))
            scenes.Draw(graphics, clock.Elapsed.TotalSeconds);
    }

    public void Dispose()
    {
        frames.Dispose();
        if (Handle != IntPtr.Zero && IsWindow(Handle)) DestroyHandle();
        window = IntPtr.Zero;
        scenes.Dispose();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr SetParent(IntPtr window, IntPtr parent);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintData data);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string name, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr window, int index);
    private delegate bool EnumCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rectangle rectangle);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr rectangle, bool erase);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}

internal sealed class DesktopFrames : IDisposable
{
    private readonly Dictionary<Rectangle, AsciiScene> scenes = new Dictionary<Rectangle, AsciiScene>();
    private readonly List<Rectangle> visible = new List<Rectangle>();

    public bool UpdateLayout(Rectangle client, Point origin, Rectangle[] monitors, Rectangle[] workAreas, Rectangle cover)
    {
        visible.Clear();
        var current = new HashSet<Rectangle>();
        for (int i = 0; i < monitors.Length; i++)
        {
            Rectangle display = monitors[i];
            display.Offset(-origin.X, -origin.Y);
            // Preserve the composition's center when Explorer clips part of a monitor.
            if (!client.IntersectsWith(display) || !current.Add(display)) continue;
            Rectangle work = workAreas[i];
            work.Inflate(-8, -8);
            if (cover.IsEmpty || !cover.Contains(work)) visible.Add(display);
        }
        foreach (Rectangle display in scenes.Keys.Where(display => !current.Contains(display)).ToArray())
        {
            scenes[display].Dispose();
            scenes.Remove(display);
        }
        return visible.Count != 0;
    }

    public void Draw(Graphics graphics, double time)
    {
        foreach (Rectangle display in visible)
        {
            AsciiScene scene;
            if (!scenes.TryGetValue(display, out scene))
                scenes.Add(display, scene = new AsciiScene(Program.LoadSceneBytes()));
            scene.EnsureViewport(display.Width, display.Height);
            int glyphs, keyGlyphs;
            Bitmap frame = scene.RenderFrame(time, out glyphs, out keyGlyphs);
            graphics.DrawImage(frame, display, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel);
        }
    }

    public void Dispose()
    {
        foreach (AsciiScene scene in scenes.Values) scene.Dispose();
        scenes.Clear();
        visible.Clear();
    }
}

