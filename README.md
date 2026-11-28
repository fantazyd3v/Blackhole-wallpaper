# Black Hole ASCII Wallpaper

[Русский](README.ru.md)

A live Windows wallpaper with a swirling accretion disk and independently shimmering glyphs. The scene renders in real time and loops seamlessly every 20 seconds.

![ASCII black hole preview](media/preview.png)

Download [Black Hole ASCII Wallpaper.exe](installers/Black%20Hole%20ASCII%20Wallpaper.exe), run it and confirm. Switch wallpapers in **Settings → Personalization → Themes**. The installer accepts Windows 10 21H2 and 22H2 and Windows 11 22H2 and newer.

To build on 64-bit Windows, run `./build.ps1 -Verify` in PowerShell. The installer is in `dist/`. Run the renderer in `dist/app/` for a windowed preview. Press F11 for fullscreen, Esc to leave fullscreen, or Space to pause.

The build uses the bundled `assets/scene.bin`. Optional image preparation uses Pillow and a locally supplied `source/blackhole.jpg`. The image samples can be regenerated with the ASCII Live Wallpaper skill’s `image-to-points.py` tool using a 3840 × 2160 canvas and a grid step of 16.

The accretion disk keeps its proportions, and the renderer extends the animated starfield to fit each display. On Windows 11 the installer and loop checks passed on 1700×1080, 3440×1440, 1080×1920, and 1280×1024. Physical multi-monitor and Windows 10 desktop testing are pending.
