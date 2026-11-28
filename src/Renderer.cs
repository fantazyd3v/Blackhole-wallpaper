using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("Black Hole ASCII Wallpaper")]
[assembly: AssemblyVersion("1.0.2.0")]

namespace BlackHoleAscii
{
    internal static class NativeMethods
    {
        [DllImport("user32.dll")]
        internal static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        internal static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
    }

    internal struct ActiveCell
    {
        public ushort GridCol;
        public ushort GridRow;
        public int ScreenX;
        public int ScreenY;
        public byte GlyphIndex;
        public byte ColorR;
        public byte ColorG;
        public byte ColorB;
        public byte Cycles;
        public float Phase;
        public float MinMul;

        // Precomputed black-hole / accretion-disk geometry
        public float BaseX;
        public float BaseY;
        public float EllRadius;
        public float EllPhi;
        public float DiskWeight;
        public float AdvectWeight;
        public float Omega;
        public float ArcWaveWeight;
        public float EdgeFade;
        public bool IsStar;
    }

    internal sealed class GlyphAtlas : IDisposable
    {
        public readonly int CellW;
        public readonly int CellH;
        public readonly byte[][] Masks;
        public readonly int[][] RowStarts, RowEnds;

        public GlyphAtlas(char[] glyphs, int cellW, int cellH)
        {
            CellW = Math.Max(5, cellW);
            CellH = Math.Max(5, cellH);
            Masks = new byte[glyphs.Length][];
            RowStarts = new int[glyphs.Length][];
            RowEnds = new int[glyphs.Length][];

            float fontPx = Math.Max(6.0f, CellH * 1.04f);
            using (Bitmap bmp = new Bitmap(CellW, CellH, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font font = new Font("Consolas", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat fmt = new StringFormat(StringFormatFlags.NoWrap))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                fmt.Alignment = StringAlignment.Center;
                fmt.LineAlignment = StringAlignment.Center;

                RectangleF rect = new RectangleF(-1.0f, -0.5f, CellW + 2f, CellH + 1f);
                for (int i = 0; i < glyphs.Length; i++)
                {
                    g.Clear(Color.Black);
                    g.DrawString(glyphs[i].ToString(), font, Brushes.White, rect, fmt);

                    BitmapData data = bmp.LockBits(
                        new Rectangle(0, 0, CellW, CellH),
                        ImageLockMode.ReadOnly,
                        PixelFormat.Format32bppArgb);
                    try
                    {
                        byte[] mask = new byte[CellW * CellH];
                        int maxVal = 0;
                        byte[] rowBuf = new byte[CellW * 4];
                        for (int y = 0; y < CellH; y++)
                        {
                            IntPtr rowPtr = new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride);
                            Marshal.Copy(rowPtr, rowBuf, 0, rowBuf.Length);
                            int dstOff = y * CellW;
                            for (int x = 0; x < CellW; x++)
                            {
                                byte v = rowBuf[x * 4 + 1];
                                if (v > maxVal) maxVal = v;
                                mask[dstOff + x] = v;
                            }
                        }

                        if (maxVal > 0)
                        {
                            float gain = 255f / maxVal;
                            for (int p = 0; p < mask.Length; p++)
                            {
                                float norm = (mask[p] * gain) / 255f;
                                int boosted = (int)(Math.Pow(norm, 0.72) * 255f + 0.5f);
                                mask[p] = (byte)(boosted > 255 ? 255 : boosted);
                            }
                        }
                        Masks[i] = mask;
                        int[] starts = RowStarts[i] = new int[CellH];
                        int[] ends = RowEnds[i] = new int[CellH];
                        for (int y = 0; y < CellH; y++)
                        {
                            int left = 0, right = CellW;
                            int row = y * CellW;
                            while (left < right && mask[row + left] == 0) left++;
                            while (left < right && mask[row + right - 1] == 0) right--;
                            starts[y] = left;
                            ends[y] = right;
                        }
                    }
                    finally
                    {
                        bmp.UnlockBits(data);
                    }
                }
            }
        }

        public void Dispose()
        {
        }
    }

    internal sealed class AsciiScene : IDisposable
    {
        public const double LoopPeriodSeconds = 20.0;
        private const int TrigTableSize = 4096;
        private const int TrigTableMask = TrigTableSize - 1;
        private const float TwoPi = (float)(Math.PI * 2.0);
        private const float InvTwoPi = (float)(1.0 / (Math.PI * 2.0));

        // ~50% key glyphs (% $ # @ &) + ~50% dense stroke glyphs
        private static readonly char[] KeyGlyphs = new char[] { '%', '$', '#', '@', '&' };
        private static readonly char[] DimGlyphs = new char[] { ':', ';', '+', '*', 'c', 'r', 'v', 'x' };
        private static readonly char[] LowMidGlyphs = new char[] { 'c', 'r', 'v', 'x', 'z', '1', '7', 's' };
        private static readonly char[] MidGlyphs = new char[] { 'a', 'e', 'o', 's', '2', '3', '4', '5', '6', '9' };
        private static readonly char[] HighGlyphs = new char[] { '0', '8', 'A', 'E', 'G', 'H', 'K', 'N', 'R', 'S' };
        private static readonly char[] CoreGlyphs = new char[] { 'B', 'D', 'M', 'Q', 'W', 'X', '0', '8' };

        public readonly char[] AllGlyphs;
        public readonly int LogicalWidth;
        public readonly int LogicalHeight;
        public readonly int GridStep;
        public readonly int GridCols;
        public readonly int GridRows;
        public readonly byte[] BaseField;

        private readonly float[] _cosLut = new float[TrigTableSize];
        private readonly float[] _sinLut = new float[TrigTableSize];
        private readonly float[] _lumLut = new float[256];

        // Black hole tilted accretion-disk frame
        private readonly float _bhCx;
        private readonly float _bhCy;
        private readonly float _tiltCos;
        private readonly float _tiltSin;
        private readonly float _diskAspect = 0.32f;

        private readonly ActiveCell[] _cells;
        public readonly int TotalCells;
        public readonly int KeyGlyphCount;

        private int _viewWidth;
        private int _viewHeight;
        private int[] _pixels;
        private GCHandle _pixelsHandle;
        private Bitmap _backBuffer;
        private GlyphAtlas _atlas;
        private GlyphAtlas _starAtlas;
        private SkyStar[] _skyStars = new SkyStar[0];

        private struct SkyStar
        {
            public int X, Y, Glyph, Cycles;
            public float Phase, Brightness;
        }

        public AsciiScene(byte[] binBytes)
        {
            AllGlyphs = BuildAllGlyphs();
            for (int i = 0; i < TrigTableSize; i++)
            {
                double ang = (i * Math.PI * 2.0) / TrigTableSize;
                _cosLut[i] = (float)Math.Cos(ang);
                _sinLut[i] = (float)Math.Sin(ang);
            }
            for (int b = 0; b < 256; b++)
            {
                if (b < 16)
                {
                    _lumLut[b] = 0.0f;
                }
                else
                {
                    float norm = (b - 16) / 239.0f;
                    float v = (float)(Math.Pow(norm, 0.98) * 1.32);
                    _lumLut[b] = v > 1.0f ? 1.0f : v;
                }
            }

            if (binBytes == null || binBytes.Length < 12)
                throw new InvalidDataException("Scene data header is missing.");

            using (MemoryStream ms = new MemoryStream(binBytes, false))
            using (BinaryReader br = new BinaryReader(ms))
            {
                uint w = br.ReadUInt32();
                uint h = br.ReadUInt32();
                uint count = br.ReadUInt32();

                if (w == 0 || h == 0 || w > 65536 || h > 65536 || (ulong)w * h > 48000000UL)
                    throw new InvalidDataException("Invalid logical canvas dimensions.");

                long expectedLen = 12L + (long)count * 5L;
                if (binBytes.Length != expectedLen)
                    throw new InvalidDataException("Corrupt point buffer length.");

                LogicalWidth = (int)w;
                LogicalHeight = (int)h;
                GridStep = 16;
                GridCols = (LogicalWidth + GridStep - 1) / GridStep;
                GridRows = (LogicalHeight + GridStep - 1) / GridStep;
                BaseField = new byte[GridCols * GridRows];

                for (int i = 0; i < (int)count; i++)
                {
                    ushort px = br.ReadUInt16();
                    ushort py = br.ReadUInt16();
                    byte bright = br.ReadByte();
                    if (px >= LogicalWidth || py >= LogicalHeight)
                        throw new InvalidDataException("Point coordinate out of canvas bounds.");

                    int col = Math.Min(GridCols - 1, px / GridStep);
                    int row = Math.Min(GridRows - 1, py / GridStep);
                    int idx = row * GridCols + col;
                    if (bright > BaseField[idx]) BaseField[idx] = bright;
                }
            }

            _bhCx = LogicalWidth * 0.61f;
            _bhCy = LogicalHeight * 0.50f;
            double tiltRad = -14.0 * Math.PI / 180.0;
            _tiltCos = (float)Math.Cos(tiltRad);
            _tiltSin = (float)Math.Sin(tiltRad);

            // Compute tight 1-cell neighborhood so moving edges never scatter outward
            byte[] haloField = new byte[GridCols * GridRows];
            for (int r = 0; r < GridRows; r++)
            {
                for (int c = 0; c < GridCols; c++)
                {
                    byte m = 0;
                    int r0 = Math.Max(0, r - 1);
                    int r1 = Math.Min(GridRows - 1, r + 1);
                    int c0 = Math.Max(0, c - 1);
                    int c1 = Math.Min(GridCols - 1, c + 1);
                    for (int rr = r0; rr <= r1; rr++)
                    {
                        int rowBase = rr * GridCols;
                        for (int cc = c0; cc <= c1; cc++)
                        {
                            byte v = BaseField[rowBase + cc];
                            if (v > m) m = v;
                        }
                    }
                    haloField[r * GridCols + c] = m;
                }
            }

            // Build active cell list (skip permanently dark space outside halo to stay fast)
            int activeCount = 0;
            for (int i = 0; i < haloField.Length; i++)
            {
                if (haloField[i] > 0) activeCount++;
            }

            _cells = new ActiveCell[activeCount];
            int k = 0;
            int keyCount = 0;
            for (int row = 0; row < GridRows; row++)
            {
                float py = row * GridStep + GridStep * 0.5f;
                float normY = py / LogicalHeight;

                for (int col = 0; col < GridCols; col++)
                {
                    int idx = row * GridCols + col;
                    byte localMax = haloField[idx];
                    if (localMax == 0) continue;

                    byte baseBright = BaseField[idx];
                    float px = col * GridStep + GridStep * 0.5f;
                    float normX = px / LogicalWidth;

                    // Starfield occupies the upper-left dark void
                    float starEdge = 0.46f - Math.Max(0.0f, normY - 0.34f) * 0.92f;
                    bool isStar = (normX < starEdge) && (baseBright > 0);
                    if (normX < starEdge && baseBright == 0)
                    {
                        // Do not smear stars into neighbors in the dark sky
                        continue;
                    }

                    uint seed = HashPoint((ushort)col, (ushort)row, (uint)idx);
                    int glyphIdx;
                    if ((seed & 1U) == 0U)
                    {
                        glyphIdx = (int)((seed >> 4) % (uint)KeyGlyphs.Length);
                        keyCount++;
                    }
                    else
                    {
                        byte toneSample = baseBright > 0 ? baseBright : (byte)(localMax * 0.55f);
                        glyphIdx = PickDensityGlyphIndex(toneSample, seed >> 4);
                    }

                    float dx = px - _bhCx;
                    float dy = py - _bhCy;
                    float ex = dx * _tiltCos + dy * _tiltSin;
                    float ey = (-dx * _tiltSin + dy * _tiltCos) / _diskAspect;
                    float ellR = (float)Math.Sqrt(ex * ex + ey * ey);
                    float ellPhi = (float)Math.Atan2(ey, ex);
                    float rNorm = ellR / (LogicalWidth * 0.35f);

                    float diskWeight = isStar ? 0.0f : Clamp01((normX - starEdge + 0.04f) / 0.10f);
                    // Advect texture strictly along the lower/front accretion disk so the upper dark sky stays razor-sharp
                    float advectWeight = isStar ? 0.0f : diskWeight * Clamp01(ey / (LogicalWidth * 0.10f) - 0.05f);
                    // Vertical gravitational lensing arc region sways gently
                    float arcWaveWeight = (!isStar && ey < 0.0f && normX >= 0.48f && normX <= 0.70f)
                        ? Clamp01(1.0f - Math.Abs(normX - 0.59f) / 0.11f) * Clamp01(-ey / (LogicalWidth * 0.14f))
                        : 0.0f;

                    // Keplerian angular speed: inner ring orbits faster than outer ring
                    float omega = 0.85f / (0.34f + rNorm);

                    byte cr, cg, cb;
                    if (localMax >= 195 || isStar)
                    {
                        cr = 255;
                        cg = 255;
                        cb = 255;
                    }
                    else
                    {
                        float cool = 1.0f - (localMax / 255.0f) * 0.65f;
                        cr = (byte)Math.Round(255.0f - 34.0f * cool);
                        cg = (byte)Math.Round(255.0f - 18.0f * cool);
                        cb = 255;
                    }

                    byte cycles = (byte)(3 + (int)((seed >> 8) % 8U)); // 3..10 cycles per 20s
                    float phase = (float)(((seed >> 12) & 0xFFFFU) / 65536.0 * Math.PI * 2.0);
                    float depthRoll = ((seed >> 28) & 0xFU) / 15.0f;

                    float minMul;
                    if (isStar)
                        minMul = 0.28f + 0.20f * depthRoll;
                    else if (localMax >= 200)
                        minMul = 0.68f + 0.12f * depthRoll;
                    else if (localMax < 65)
                        minMul = 0.60f + 0.16f * depthRoll; // keep outer contours cohesive, less speckled
                    else
                        minMul = 0.46f + 0.16f * depthRoll;

                    ActiveCell cell;
                    cell.GridCol = (ushort)col;
                    cell.GridRow = (ushort)row;
                    cell.ScreenX = 0;
                    cell.ScreenY = 0;
                    cell.GlyphIndex = (byte)glyphIdx;
                    cell.ColorR = cr;
                    cell.ColorG = cg;
                    cell.ColorB = cb;
                    cell.Cycles = cycles;
                    cell.Phase = phase;
                    cell.MinMul = minMul;
                    cell.BaseX = px;
                    cell.BaseY = py;
                    cell.EllRadius = ellR;
                    cell.EllPhi = ellPhi;
                    cell.DiskWeight = diskWeight;
                    cell.AdvectWeight = advectWeight;
                    cell.Omega = omega;
                    cell.ArcWaveWeight = arcWaveWeight;
                    cell.IsStar = isStar;
                    // The source artwork touches the upper/right edges. Fade its cut ends into the sky.
                    cell.EdgeFade = isStar ? 1 : Smooth01(py / (LogicalHeight * .068f))
                        * Smooth01((LogicalWidth - px) / (LogicalWidth * .048f));
                    _cells[k++] = cell;
                }
            }

            if (k < _cells.Length)
            {
                ActiveCell[] trimmed = new ActiveCell[k];
                Array.Copy(_cells, trimmed, k);
                _cells = trimmed;
            }
            TotalCells = _cells.Length;
            KeyGlyphCount = keyCount;
        }

        private float FastCos(float rad)
        {
            int idx = (int)(rad * InvTwoPi * TrigTableSize) & TrigTableMask;
            return _cosLut[idx];
        }

        private float FastSin(float rad)
        {
            int idx = (int)(rad * InvTwoPi * TrigTableSize) & TrigTableMask;
            return _sinLut[idx];
        }

        private static float Clamp01(float v)
        {
            if (v < 0.0f) return 0.0f;
            if (v > 1.0f) return 1.0f;
            return v;
        }

        private static float Smooth01(float value)
        {
            float x = Clamp01(value);
            return x * x * (3 - 2 * x);
        }

        private float SampleFieldBilinear(float px, float py)
        {
            float gx = px / GridStep - 0.5f;
            float gy = py / GridStep - 0.5f;
            int x0 = (int)Math.Floor(gx);
            int y0 = (int)Math.Floor(gy);
            float fx = gx - x0;
            float fy = gy - y0;

            if (x0 < 0) { x0 = 0; fx = 0.0f; }
            else if (x0 >= GridCols - 1) { x0 = GridCols - 2; fx = 1.0f; }
            if (y0 < 0) { y0 = 0; fy = 0.0f; }
            else if (y0 >= GridRows - 1) { y0 = GridRows - 2; fy = 1.0f; }

            int row0 = y0 * GridCols + x0;
            int row1 = row0 + GridCols;

            float v00 = BaseField[row0];
            float v10 = BaseField[row0 + 1];
            float v01 = BaseField[row1];
            float v11 = BaseField[row1 + 1];

            float top = v00 + (v10 - v00) * fx;
            float bot = v01 + (v11 - v01) * fx;
            return top + (bot - top) * fy;
        }

        private float SampleElliptical(float ellR, float ellPhi)
        {
            float ex = ellR * FastCos(ellPhi);
            float ey = ellR * FastSin(ellPhi) * _diskAspect;
            float px = _bhCx + ex * _tiltCos - ey * _tiltSin;
            float py = _bhCy + ex * _tiltSin + ey * _tiltCos;
            return SampleFieldBilinear(px, py);
        }

        private char[] BuildAllGlyphs()
        {
            int total = KeyGlyphs.Length + DimGlyphs.Length + LowMidGlyphs.Length + MidGlyphs.Length + HighGlyphs.Length + CoreGlyphs.Length;
            char[] arr = new char[total];
            int idx = 0;
            Array.Copy(KeyGlyphs, 0, arr, idx, KeyGlyphs.Length); idx += KeyGlyphs.Length;
            Array.Copy(DimGlyphs, 0, arr, idx, DimGlyphs.Length); idx += DimGlyphs.Length;
            Array.Copy(LowMidGlyphs, 0, arr, idx, LowMidGlyphs.Length); idx += LowMidGlyphs.Length;
            Array.Copy(MidGlyphs, 0, arr, idx, MidGlyphs.Length); idx += MidGlyphs.Length;
            Array.Copy(HighGlyphs, 0, arr, idx, HighGlyphs.Length); idx += HighGlyphs.Length;
            Array.Copy(CoreGlyphs, 0, arr, idx, CoreGlyphs.Length);
            return arr;
        }

        private static int PickDensityGlyphIndex(byte bright, uint seed)
        {
            int offset = KeyGlyphs.Length;
            if (bright < 35)
                return offset + (int)(seed % (uint)DimGlyphs.Length);
            offset += DimGlyphs.Length;

            if (bright < 90)
                return offset + (int)(seed % (uint)LowMidGlyphs.Length);
            offset += LowMidGlyphs.Length;

            if (bright < 160)
                return offset + (int)(seed % (uint)MidGlyphs.Length);
            offset += MidGlyphs.Length;

            if (bright < 220)
                return offset + (int)(seed % (uint)HighGlyphs.Length);
            offset += HighGlyphs.Length;

            return offset + (int)(seed % (uint)CoreGlyphs.Length);
        }

        private static uint HashPoint(ushort x, ushort y, uint idx)
        {
            uint h = 2166136261U;
            h = (h ^ x) * 16777619U;
            h = (h ^ y) * 16777619U;
            h = (h ^ idx) * 16777619U;
            h ^= h >> 16;
            h *= 0x85EBCA6BU;
            h ^= h >> 13;
            h *= 0xC2B2AE35U;
            h ^= h >> 16;
            return h;
        }

        internal void EnsureViewport(int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            if (width == _viewWidth && height == _viewHeight && _backBuffer != null) return;

            ReleaseViewportResources();

            _viewWidth = width;
            _viewHeight = height;
            _pixels = new int[checked(width * height)];
            _pixelsHandle = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
            _backBuffer = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, _pixelsHandle.AddrOfPinnedObject());

            // Leave a small safe margin around the fitted canvas, including glyph overhang.
            float scale = .96f * Math.Min((float)width / LogicalWidth, (float)height / LogicalHeight);
            int drawW = (int)Math.Round(LogicalWidth * scale);
            int drawH = (int)Math.Round(LogicalHeight * scale);
            int offX = (width - drawW) / 2;
            int offY = (height - drawH) / 2;

            // Slightly fuller cell size (1.10x step) keeps lines dense without smearing edges
            int cellSize = Math.Max(6, (int)Math.Round(GridStep * scale * 1.10));
            _atlas = new GlyphAtlas(AllGlyphs, cellSize, cellSize);
            PrepareSky(new Rectangle(offX, offY, drawW, drawH));
            int halfW = _atlas.CellW / 2;
            int halfH = _atlas.CellH / 2;

            for (int i = 0; i < _cells.Length; i++)
            {
                _cells[i].ScreenX = offX + (int)Math.Round(_cells[i].BaseX * scale) - halfW;
                _cells[i].ScreenY = offY + (int)Math.Round(_cells[i].BaseY * scale) - halfH;
            }
        }

        private void PrepareSky(Rectangle scene)
        {
            int size = Math.Max(6, Math.Min(16, Math.Min(_viewWidth, _viewHeight) / 115));
            _starAtlas = new GlyphAtlas(new[] { '.', '+', '*', '%', '#', '@', '&', '$' }, size, size);

            // Viewport-relative spacing keeps the added sky sparse at any DPI or orientation.
            int spacing = Math.Max(18, Math.Min(_viewWidth, _viewHeight) / 26);
            var stars = new System.Collections.Generic.List<SkyStar>();
            Rectangle inner = scene;
            inner.Inflate(-scene.Width / 35, -scene.Height / 35);
            for (int row = 0, y = 0; y < _viewHeight; row++, y += spacing)
            {
                for (int col = 0, x = 0; x < _viewWidth; col++, x += spacing)
                {
                    uint seed = HashPoint((ushort)col, (ushort)row, 2419);
                    int centerX = x + (int)((seed >> 4) % (uint)spacing);
                    int centerY = y + (int)((seed >> 15) % (uint)spacing);
                    if (centerX < size || centerY < size || centerX >= _viewWidth - size
                        || centerY >= _viewHeight - size || inner.Contains(centerX, centerY)) continue;
                    if ((seed & 7) >= 3) continue;
                    stars.Add(new SkyStar {
                        X = centerX - size / 2, Y = centerY - size / 2,
                        Glyph = (int)((seed >> 12) & 7), Cycles = 3 + (int)((seed >> 27) & 7),
                        Phase = (seed & 4095) * (TwoPi / 4096),
                        Brightness = 23 + ((seed >> 20) & 63)
                    });
                }
            }
            _skyStars = stars.ToArray();
        }

        private void PaintSky(float loopAngle)
        {
            int size = _starAtlas.CellW;
            foreach (SkyStar star in _skyStars)
            {
                int brightness = (int)(star.Brightness * (.70f + .30f * FastCos(loopAngle * star.Cycles + star.Phase)));
                byte[] mask = _starAtlas.Masks[star.Glyph];
                for (int y = 0; y < size; y++)
                {
                    int maskRow = y * size;
                    int dest = (star.Y + y) * _viewWidth + star.X;
                    for (int x = 0; x < size; x++)
                    {
                        int tone = mask[maskRow + x] * brightness >> 8;
                        _pixels[dest + x] = tone * 0x010101;
                    }
                }
            }
        }

        public Bitmap RenderFrame(double elapsedSeconds, out int visibleCount, out int visibleKeyCount)
        {
            visibleCount = 0;
            visibleKeyCount = 0;
            if (_backBuffer == null || _atlas == null)
                return null;

            Array.Clear(_pixels, 0, _pixels.Length);

            double u = (elapsedSeconds % LoopPeriodSeconds) / LoopPeriodSeconds;
            if (u < 0.0) u += 1.0;
            float twoPiU = (float)(Math.PI * 2.0 * u);
            PaintSky(twoPiU);

            // Dual-phase flow advection parameters (seamless endless orbital rotation)
            float p0 = (float)u;
            float p1 = (float)(u + 0.5);
            if (p1 >= 1.0f) p1 -= 1.0f;
            float w0 = 1.0f - Math.Abs(2.0f * p0 - 1.0f);
            float w1 = 1.0f - w0;
            float shift0 = p0 - 0.5f;
            float shift1 = p1 - 0.5f;

            int viewW = _viewWidth;
            int viewH = _viewHeight;
            int cellW = _atlas.CellW;
            int cellH = _atlas.CellH;
            byte[][] masks = _atlas.Masks;
            int[] pixels = _pixels;
            float invDiskScale = 1.0f / (LogicalWidth * 0.35f);
            float invHeight = 1.0f / LogicalHeight;

            for (int i = 0; i < _cells.Length; i++)
            {
                ActiveCell p = _cells[i];
                int sx = p.ScreenX;
                int sy = p.ScreenY;
                if (sx + cellW <= 0 || sy + cellH <= 0 || sx >= viewW || sy >= viewH)
                    continue;

                float sampledBright;
                float streamMod = 1.0f;

                if (p.IsStar)
                {
                    sampledBright = BaseField[p.GridRow * GridCols + p.GridCol];
                }
                else
                {
                    float rNorm = p.EllRadius * invDiskScale;
                    float baseEnvelope = BaseField[p.GridRow * GridCols + p.GridCol];
                    float edgeMask = Clamp01((baseEnvelope - 8.0f) / 22.0f);

                    // Gravitational lensing deformation (quadrupole & trefoil spacetime ripples)
                    float deform =
                        0.045f * FastSin(2.0f * p.EllPhi - twoPiU * 1.0f + rNorm * 4.2f) +
                        0.024f * FastCos(3.0f * p.EllPhi + twoPiU * 2.0f - rNorm * 2.5f);
                    float rWarped = p.EllRadius * (1.0f + deform * p.DiskWeight * edgeMask);

                    // Subtle frame-dragging angular wobble
                    float phiBase = p.EllPhi + 0.048f * FastSin(twoPiU * 1.0f + rNorm * 5.0f - p.EllPhi) * p.DiskWeight * edgeMask;

                    if (p.ArcWaveWeight > 0.01f)
                    {
                        // Gravitational-lensing sway on the vertical Einstein arc
                        float swayX = 24.0f * FastSin(twoPiU * 1.0f + p.BaseY * invHeight * 5.2f) * p.ArcWaveWeight * edgeMask;
                        float swayY = 10.0f * FastCos(twoPiU * 2.0f + p.BaseY * invHeight * 4.0f) * p.ArcWaveWeight * edgeMask;
                        sampledBright = SampleFieldBilinear(p.BaseX - swayX, p.BaseY - swayY) * (0.35f + 0.65f * edgeMask);
                    }
                    else if (p.AdvectWeight > 0.01f)
                    {
                        // Dual-phase orbital texture advection along the tilted accretion ring
                        float phi0 = phiBase - p.Omega * shift0 * p.AdvectWeight;
                        float phi1 = phiBase - p.Omega * shift1 * p.AdvectWeight;
                        float advSample = w0 * SampleElliptical(rWarped, phi0) + w1 * SampleElliptical(rWarped, phi1);
                        sampledBright = advSample * (0.20f + 0.80f * edgeMask);
                    }
                    else
                    {
                        sampledBright = baseEnvelope;
                    }

                    // Continuous 360-deg Keplerian plasma filaments + relativistic Doppler beaming
                    float stream1 = FastCos(3.0f * p.EllPhi - twoPiU * 2.0f - rNorm * 8.0f);
                    float stream2 = FastCos(6.0f * p.EllPhi - twoPiU * 4.0f - rNorm * 13.0f);
                    float doppler = 1.0f + 0.12f * FastCos(p.EllPhi - 2.6f - twoPiU * 1.0f) * p.AdvectWeight;
                    streamMod = (0.84f + 0.13f * stream1 + 0.07f * stream2) * doppler;
                }

                int brightIdx = (int)(sampledBright + 0.5f);
                if (brightIdx < 16) continue;
                if (brightIdx > 255) brightIdx = 255;

                float cosT = FastCos(twoPiU * p.Cycles + p.Phase);
                float twinkle = p.MinMul + (1.0f - p.MinMul) * (0.5f + 0.5f * cosT);

                float coreBoost = brightIdx >= 180 ? 1.22f : 1.06f;
                float intensity = _lumLut[brightIdx] * twinkle * streamMod * coreBoost * p.EdgeFade;
                if (intensity <= 0.03f) continue;
                if (intensity > 1.0f) intensity = 1.0f;

                visibleCount++;
                if (p.GlyphIndex < KeyGlyphs.Length) visibleKeyCount++;

                int cr = (int)(p.ColorR * intensity + 0.5f);
                int cg = (int)(p.ColorG * intensity + 0.5f);
                int cb = (int)(p.ColorB * intensity + 0.5f);

                byte[] mask = masks[p.GlyphIndex];
                int[] starts = _atlas.RowStarts[p.GlyphIndex];
                int[] ends = _atlas.RowEnds[p.GlyphIndex];

                int x0 = sx < 0 ? -sx : 0;
                int y0 = sy < 0 ? -sy : 0;
                int x1 = sx + cellW > viewW ? viewW - sx : cellW;
                int y1 = sy + cellH > viewH ? viewH - sy : cellH;

                for (int gy = y0; gy < y1; gy++)
                {
                    int maskRow = gy * cellW;
                    int dstRow = (sy + gy) * viewW + sx;
                    int from = Math.Max(x0, starts[gy]), to = Math.Min(x1, ends[gy]);
                    for (int gx = from; gx < to; gx++)
                    {
                        int alpha = mask[maskRow + gx];
                        if (alpha == 0) continue;

                        int r = (cr * alpha) >> 8;
                        int g = (cg * alpha) >> 8;
                        int b = (cb * alpha) >> 8;

                        int dstIdx = dstRow + gx;
                        int existing = pixels[dstIdx];
                        if (existing == 0)
                        {
                            pixels[dstIdx] = (r << 16) | (g << 8) | b;
                        }
                        else
                        {
                            int er = (existing >> 16) & 0xFF;
                            int eg = (existing >> 8) & 0xFF;
                            int eb = existing & 0xFF;
                            if (r > er) er = r;
                            if (g > eg) eg = g;
                            if (b > eb) eb = b;
                            pixels[dstIdx] = (er << 16) | (eg << 8) | eb;
                        }
                    }
                }
            }

            return _backBuffer;
        }

        public bool BuffersMatch(int[] other)
        {
            if (other == null || _pixels == null || other.Length != _pixels.Length)
                return false;
            for (int i = 0; i < _pixels.Length; i++)
            {
                if (_pixels[i] != other[i]) return false;
            }
            return true;
        }

        public int[] ClonePixels()
        {
            int[] copy = new int[_pixels.Length];
            Array.Copy(_pixels, copy, _pixels.Length);
            return copy;
        }

        private void ReleaseViewportResources()
        {
            if (_backBuffer != null)
            {
                _backBuffer.Dispose();
                _backBuffer = null;
            }
            if (_pixelsHandle.IsAllocated)
            {
                _pixelsHandle.Free();
            }
            _pixels = null;
            if (_atlas != null)
            {
                _atlas.Dispose();
                _atlas = null;
            }
        }

        public void Dispose()
        {
            ReleaseViewportResources();
        }
    }

    internal sealed class WallpaperForm : Form
    {
        private readonly AsciiScene _scene;
        private readonly Timer _timer;
        private readonly Stopwatch _clock;
        private double _pausedOffset;
        private bool _paused;
        private bool _isFullscreen;
        private FormBorderStyle _savedBorderStyle;
        private FormWindowState _savedWindowState;
        private Rectangle _savedBounds;

        public WallpaperForm(AsciiScene scene)
        {
            _scene = scene;
            Text = "Black Hole - ASCII Live Wallpaper";
            BackColor = Color.Black;
            ClientSize = new Size(1280, 720);
            MinimumSize = new Size(480, 270);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Opaque,
                true);

            _clock = Stopwatch.StartNew();
            _timer = new Timer();
            _timer.Interval = 33; // ~30 FPS
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private double CurrentTimeSeconds()
        {
            return _paused ? _pausedOffset : _pausedOffset + _clock.Elapsed.TotalSeconds;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Minimized) return;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState != FormWindowState.Minimized && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                _scene.EnsureViewport(ClientSize.Width, ClientSize.Height);
                Invalidate();
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            _scene.EnsureViewport(ClientSize.Width, ClientSize.Height);
            int vis, visKey;
            Bitmap frame = _scene.RenderFrame(CurrentTimeSeconds(), out vis, out visKey);
            if (frame != null)
            {
                e.Graphics.CompositingMode = CompositingMode.SourceCopy;
                e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                e.Graphics.DrawImageUnscaled(frame, 0, 0);
            }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            ToggleFullscreen();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F11 || (e.Alt && e.KeyCode == Keys.Enter))
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape && _isFullscreen)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space)
            {
                if (_paused)
                {
                    _clock.Restart();
                    _paused = false;
                }
                else
                {
                    _pausedOffset += _clock.Elapsed.TotalSeconds;
                    _clock.Stop();
                    _paused = true;
                }
                e.Handled = true;
            }
        }

        private void ToggleFullscreen()
        {
            if (!_isFullscreen)
            {
                _savedBorderStyle = FormBorderStyle;
                _savedWindowState = WindowState;
                _savedBounds = Bounds;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
                _isFullscreen = true;
            }
            else
            {
                FormBorderStyle = _savedBorderStyle;
                WindowState = _savedWindowState;
                if (_savedWindowState == FormWindowState.Normal)
                {
                    Bounds = _savedBounds;
                }
                _isFullscreen = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        internal static byte[] LoadSceneBytes()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("BlackHoleAscii.scene.bin"))
            {
                if (s != null)
                {
                    byte[] data = new byte[s.Length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = s.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return data;
                }
            }

            string diskPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scene.bin");
            if (File.Exists(diskPath))
                return File.ReadAllBytes(diskPath);

            throw new FileNotFoundException("Embedded resource BlackHoleAscii.scene.bin not found.");
        }

        private static void RunSnapshot(AsciiScene scene, string outputDir)
        {
            Directory.CreateDirectory(outputDir);
            scene.EnsureViewport(1920, 1080);

            double[] times = new double[] { 0.0, 5.0, 10.0, 20.0 };
            int[] firstPixels = null;
            bool loopExact = false;
            int vis0 = 0, visKey0 = 0;

            foreach (double t in times)
            {
                int vis, visKey;
                Bitmap bmp = scene.RenderFrame(t, out vis, out visKey);
                if (t == 0.0)
                {
                    firstPixels = scene.ClonePixels();
                    vis0 = vis;
                    visKey0 = visKey;
                }
                if (t == 20.0) loopExact = scene.BuffersMatch(firstPixels);

                string fileName = string.Format(CultureInfo.InvariantCulture, "frame_{0:00}s.png", (int)t);
                bmp.Save(Path.Combine(outputDir, fileName), ImageFormat.Png);
            }

            // Also render a portrait verification frame
            scene.EnsureViewport(1080, 1920);
            int pVis, pVisKey;
            Bitmap portrait = scene.RenderFrame(0.0, out pVis, out pVisKey);
            portrait.Save(Path.Combine(outputDir, "frame_portrait.png"), ImageFormat.Png);

            // Benchmark 60 frames at 1920x1080
            scene.EnsureViewport(1920, 1080);
            int bVis, bVisKey;
            scene.RenderFrame(0.0, out bVis, out bVisKey);
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < 60; i++)
            {
                scene.RenderFrame(i * 0.033, out bVis, out bVisKey);
            }
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 60.0;
            double memMb = Process.GetCurrentProcess().PrivateMemorySize64 / (1024.0 * 1024.0);

            double keyRatio = vis0 > 0 ? (100.0 * visKey0 / vis0) : 0.0;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "GridCells: {0}x{1} (active pool: {2})", scene.GridCols, scene.GridRows, scene.TotalCells));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "VisibleGlyphs@0s: {0}", vis0));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "VisibleKeyGlyphs (%$#@&): {0} ({1:F2}%)", visKey0, keyRatio));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "LoopExact (t=0 == t=20): {0}", loopExact));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "AvgFrameTime1080pMs: {0:F2}", avgMs));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "PrivateMemoryMB: {0:F2}", memMb));
            File.WriteAllText(Path.Combine(outputDir, "verify.txt"), sb.ToString(), Encoding.UTF8);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (!NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                    NativeMethods.SetProcessDPIAware();
            }
            catch
            {
                NativeMethods.SetProcessDPIAware();
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 1 && args[0] == "--desktop")
            {
                DesktopTheme.Run();
                return 0;
            }

            byte[] binBytes = LoadSceneBytes();
            using (AsciiScene scene = new AsciiScene(binBytes))
            {
                if (args != null && args.Length >= 2 && string.Equals(args[0], "--snapshot", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length == 2)
                    {
                        RunSnapshot(scene, args[1]);
                        return 0;
                    }
                    if (args.Length < 5 || (args.Length - 3) % 2 != 0) return 2;
                    int width = int.Parse(args[1], CultureInfo.InvariantCulture);
                    int height = int.Parse(args[2], CultureInfo.InvariantCulture);
                    scene.EnsureViewport(width, height);
                    for (int i = 3; i < args.Length; i += 2)
                    {
                        int visible, keyGlyphs;
                        double time = double.Parse(args[i], CultureInfo.InvariantCulture);
                        scene.RenderFrame(time, out visible, out keyGlyphs).Save(args[i + 1], ImageFormat.Png);
                    }
                    return 0;
                }

                using (WallpaperForm form = new WallpaperForm(scene))
                {
                    Application.Run(form);
                }
            }
            return 0;
        }
    }
}
