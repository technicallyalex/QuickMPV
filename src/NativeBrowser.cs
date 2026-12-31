using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class NativeBrowserIndex : SafeHandleZeroOrMinusOneIsInvalid {
    const string Library = "quickmpv_browser.dll";
    static readonly long MaximumFileTime = DateTime.MaxValue.Ticks - new DateTime(1601, 1, 1).Ticks;
    NativeBrowserIndex() : base(true) { }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Cancelled();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Visitor(IntPtr path, int pathLength, IntPtr relative, int relativeLength, long size, long modified, int video);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int qmpv_scan(string path, int length, int recursive, Cancelled cancelled, out NativeBrowserIndex index);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    static extern void qmpv_visit(NativeBrowserIndex index, Visitor visitor);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int qmpv_query(NativeBrowserIndex index, int sort, string filter, int filterLength, [Out] int[] results);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    static extern void qmpv_free(IntPtr index);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int qmpv_thumbnail(string engine, int engineLength, string input, int inputLength,
        string output, int outputLength, double position, int poster, int inspector);

    internal static NativeBrowserIndex Scan(string path, bool recursive, CancellationToken stop) {
        NativeBrowserIndex index;
        int result = qmpv_scan(path, path.Length, recursive ? 1 : 0, () => stop.IsCancellationRequested ? 1 : 0, out index);
        if (result == 0) return index;
        if (index != null) index.Dispose();
        stop.ThrowIfCancellationRequested();
        throw new Win32Exception(result);
    }

    internal void Read(Action<string, string, long, DateTime, bool> add) {
        qmpv_visit(this, (path, pathLength, relative, relativeLength, size, modified, video) =>
            add(Marshal.PtrToStringUni(path, pathLength), Marshal.PtrToStringUni(relative, relativeLength),
                size, DateTime.FromFileTimeUtc(Math.Max(0, Math.Min(modified, MaximumFileTime))), video != 0));
    }

    internal int Query(int sort, string filter, int[] results) {
        return qmpv_query(this, sort, filter, filter.Length, results);
    }

    internal static bool DecodeThumbnail(string engine, string input, string output, double position, bool poster, bool inspector) {
        return qmpv_thumbnail(engine, engine.Length, input, input.Length, output, output.Length,
            position, poster ? 1 : 0, inspector ? 1 : 0) != 0;
    }

    protected override bool ReleaseHandle() {
        qmpv_free(handle);
        return true;
    }
}
