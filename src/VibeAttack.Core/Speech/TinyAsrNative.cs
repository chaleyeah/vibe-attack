using System.Runtime.InteropServices;
using System.Text;

namespace VibeAttack.Core.Speech;

internal static class TinyAsrNative
{
    private const string LibraryName = "tinyasr";

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint tinyasr_version();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_load_file(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
        byte[] err,
        nuint errLen);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_free(IntPtr models);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint tinyasr_chunk_ms(IntPtr models);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_set_threads(IntPtr models, uint threads);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_session_new(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
        IntPtr clock,
        uint beam,
        int lowCpu,
        byte[] err,
        nuint errLen);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_session_push(
        IntPtr session,
        [In] float[] pcm,
        nuint sampleCount);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_session_finish(IntPtr session);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_session_set_context(
        IntPtr session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? description,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? caption,
        float score);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_session_free(IntPtr session);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_file_new(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
        uint beam,
        byte[] err,
        nuint errLen);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_file_set_context(
        IntPtr file,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? description,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? caption,
        float score);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_file_push(
        IntPtr file,
        [In] float[] pcm,
        nuint sampleCount);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_file_finish(IntPtr file);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr tinyasr_file_next(IntPtr file);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void tinyasr_file_free(IntPtr file);

    public static string ReadErr(byte[] buf)
    {
        if (buf is null || buf.Length == 0)
        {
            return "Unknown TinyASR error.";
        }

        var zero = Array.IndexOf(buf, (byte)0);
        var len = zero >= 0 ? zero : buf.Length;
        var msg = Encoding.UTF8.GetString(buf, 0, len).Trim();
        return string.IsNullOrEmpty(msg) ? "Unknown TinyASR error." : msg;
    }
}
