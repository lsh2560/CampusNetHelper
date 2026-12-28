using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

// Records every frame Windows really puts on the screen (DXGI desktop duplication), for
// one rectangle only, reduced to every fourth pixel. Screenshots taken now and then miss
// a flash that lasts a single frame; this does not. Used by FlickerVerify only.
internal sealed class ScreenRecorder : IDisposable
{
    internal const int Step = 4;
    internal sealed class Frame { internal long Ticks; internal int Skipped; internal byte[] Pixels; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct OutputDesc
    { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public int Left, Top, Right, Bottom; public int Attached, Rotation; public IntPtr Monitor; }
    [StructLayout(LayoutKind.Sequential)] private struct FrameInfo
    { public long Present, Mouse; public uint Accumulated; public int Coalesced, Masked, PointerX, PointerY, PointerVisible; public uint Metadata, PointerShape; }
    [StructLayout(LayoutKind.Sequential)] private struct TextureDesc
    { public uint Width, Height, Mips, Array; public int Format; public uint Samples, Quality; public int Usage; public uint Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Query(IntPtr self, ref Guid id, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Enumerate(IntPtr self, uint index, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Describe(IntPtr self, out OutputDesc desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Duplicate(IntPtr self, IntPtr device, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Acquire(IntPtr self, uint wait, out FrameInfo info, out IntPtr resource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Plain(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture(IntPtr self, ref TextureDesc desc, IntPtr data, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyRegion(IntPtr self, IntPtr target, uint targetIndex, uint x, uint y, uint z, IntPtr source, uint sourceIndex, ref Box box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapResource(IntPtr self, IntPtr resource, uint index, uint type, uint flags, out Mapped mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapResource(IntPtr self, IntPtr resource, uint index);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);

    private static T Method<T>(IntPtr item, int slot) where T : class
    { return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(item), slot * IntPtr.Size), typeof(T)) as T; }
    private static IntPtr As(IntPtr item, string id) { Guid g = new Guid(id); IntPtr r; Check(Method<Query>(item, 0)(item, ref g, out r), "QueryInterface"); return r; }
    private static void Check(int code, string what) { if (code < 0) throw new InvalidOperationException(what + " 0x" + code.ToString("X8")); }

    private readonly Rectangle area;
    private readonly IntPtr device, context, duplication, staging;
    private readonly Acquire acquire; private readonly Plain releaseFrame; private readonly CopyRegion copy; private readonly MapResource map; private readonly UnmapResource unmap;
    private readonly int originX, originY;
    private readonly byte[] row;
    internal readonly int Width, Height;
    private readonly Stack<byte[]> pool = new Stack<byte[]>();
    private readonly List<Frame> frames = new List<Frame>();
    private volatile bool running = true, recording;
    private readonly Thread thread;
    internal string Problem;

    internal ScreenRecorder(Rectangle region)
    {
        area = region; Width = area.Width / Step; Height = area.Height / Step; row = new byte[area.Width * 4];
        Guid id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); IntPtr factory; Check(CreateDXGIFactory1(ref id, out factory), "factory");
        IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero; OutputDesc desc = new OutputDesc(); bool found = false;
        for (uint a = 0; !found && Method<Enumerate>(factory, 12)(factory, a, out adapter) >= 0; a++)
            for (uint o = 0; !found && Method<Enumerate>(adapter, 7)(adapter, o, out output) >= 0; o++)
            { Method<Describe>(output, 7)(output, out desc); found = desc.Attached != 0 && Rectangle.FromLTRB(desc.Left, desc.Top, desc.Right, desc.Bottom).Contains(area); }
        if (!found) throw new InvalidOperationException("no screen contains the window");
        originX = area.X - desc.Left; originY = area.Y - desc.Top;
        int level; Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context), "device");
        IntPtr output1 = As(output, "00cddea8-939b-4b83-a340-a685226666cc");
        Check(Method<Duplicate>(output1, 22)(output1, device, out duplication), "duplication");
        var wanted = new TextureDesc { Width = (uint)area.Width, Height = (uint)area.Height, Mips = 1, Array = 1, Format = 87, Samples = 1, Usage = 3, Cpu = 0x20000 };
        Check(Method<CreateTexture>(device, 5)(device, ref wanted, IntPtr.Zero, out staging), "texture");
        acquire = Method<Acquire>(duplication, 8); releaseFrame = Method<Plain>(duplication, 14);
        copy = Method<CopyRegion>(context, 46); map = Method<MapResource>(context, 14); unmap = Method<UnmapResource>(context, 15);
        for (int i = 0; i < 160; i++) pool.Push(new byte[Width * Height * 4]);
        thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "ScreenRecorder" }; thread.Start();
    }

    internal void Begin() { lock (frames) { foreach (Frame f in frames) pool.Push(f.Pixels); frames.Clear(); } recording = true; }
    internal Frame[] End() { recording = false; lock (frames) return frames.ToArray(); }

    private void Loop()
    {
        try
        {
            while (running)
            {
                FrameInfo info; IntPtr resource; int code = acquire(duplication, 30, out info, out resource);
                if (code == unchecked((int)0x887A0027)) continue;   // nothing changed on the screen
                Check(code, "acquire");
                if (info.Present != 0 && recording) Keep(resource, info);
                Marshal.Release(resource); releaseFrame(duplication);
            }
        }
        catch (Exception ex) { Problem = ex.Message; }
    }
    private void Keep(IntPtr resource, FrameInfo info)
    {
        IntPtr texture = As(resource, "6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        var box = new Box { Left = (uint)originX, Top = (uint)originY, Front = 0, Right = (uint)(originX + area.Width), Bottom = (uint)(originY + area.Height), Back = 1 };
        copy(context, staging, 0, 0, 0, 0, texture, 0, ref box); Marshal.Release(texture);
        Mapped m; Check(map(context, staging, 0, 1, 0, out m), "map");
        byte[] pixels; lock (frames) pixels = pool.Count > 0 ? pool.Pop() : null;
        if (pixels != null)
        {
            int at = 0;
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(new IntPtr(m.Data.ToInt64() + (long)(y * Step) * m.RowPitch), row, 0, row.Length);
                for (int x = 0; x < Width; x++) { int s = x * Step * 4; pixels[at++] = row[s]; pixels[at++] = row[s + 1]; pixels[at++] = row[s + 2]; pixels[at++] = 255; }
            }
            lock (frames) frames.Add(new Frame { Ticks = info.Present, Skipped = Math.Max(0, (int)info.Accumulated - 1), Pixels = pixels });
        }
        unmap(context, staging, 0);
    }
    internal void Save(byte[] pixels, string path)
    {
        using (var b = new Bitmap(Width, Height, PixelFormat.Format32bppRgb))
        { BitmapData d = b.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, b.PixelFormat); Marshal.Copy(pixels, 0, d.Scan0, pixels.Length); b.UnlockBits(d); b.Save(path, ImageFormat.Png); }
    }
    public void Dispose() { running = false; thread.Join(500); }
}
