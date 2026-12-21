using System.Reflection;
using System.Runtime.InteropServices;

namespace ChurchLive.Engine;

/// <summary>
/// Minimal P/Invoke surface over the GStreamer C API. We deliberately avoid the gstreamer-sharp
/// bindings: the engine only needs parse_launch, state changes and the bus, and a tiny hand-written
/// layer is easier to keep working across GStreamer releases.
/// </summary>
internal static unsafe partial class Gst
{
    private const string GstLib = "gstreamer-1.0-0";
    private const string GLib = "glib-2.0-0";
    private const string GObject = "gobject-2.0-0";

    public enum State { VoidPending = 0, Null = 1, Ready = 2, Paused = 3, Playing = 4 }

    public enum StateChangeReturn { Failure = 0, Success = 1, Async = 2, NoPreroll = 3 }

    [Flags]
    public enum MessageType : uint
    {
        Eos = 1 << 0,
        Error = 1 << 1,
        Warning = 1 << 2,
        Info = 1 << 3,
        StateChanged = 1 << 6,
    }

    // GstMessage layout is part of the stable GStreamer 1.x ABI (64-bit):
    // GstMiniObject is 64 bytes, followed by GstMessageType type, guint64 timestamp, GstObject* src.
    private const int MessageTypeOffset = 64;
    private const int MessageSrcOffset = 80;

    // GError: GQuark domain, gint code, gchar* message.
    private const int GErrorMessageOffset = 8;

    private static bool _initialized;

    public static bool IsInitialized => _initialized;

    /// <summary>The GStreamer installation in use (Windows), for the log.</summary>
    public static string? RootPath { get; private set; }

    /// <summary>
    /// Locates the GStreamer runtime and initializes it. On Windows the official MSVC installer sets
    /// GSTREAMER_1_0_ROOT_MSVC_X86_64; its bin folder is added to PATH so dependent DLLs resolve.
    /// </summary>
    public static void Init()
    {
        if (_initialized) return;

        if (OperatingSystem.IsWindows())
        {
            var root = FindWindowsRoot();
            if (root is null)
            {
                throw new InvalidOperationException(
                    "GStreamer runtime not found. Install the MSVC x86_64 runtime from gstreamer.freedesktop.org.");
            }

            RootPath = root;
            if (IsBundled(root)) UseBundledPlugins(root);

            var bin = Path.Combine(root, "bin");
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!path.Contains(bin, StringComparison.OrdinalIgnoreCase))
            {
                Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            }
        }
        else
        {
            NativeLibrary.SetDllImportResolver(typeof(Gst).Assembly, ResolveUnix);
        }

        gst_init(IntPtr.Zero, IntPtr.Zero);
        _initialized = true;
    }

    /// <summary>
    /// The GStreamer installer sets GSTREAMER_1_0_ROOT_MSVC_X86_64, but a process started before the next
    /// sign-in does not see it yet, so the default install folders are checked as well.
    /// </summary>
    private static string? FindWindowsRoot()
    {
        string?[] candidates =
        [
            // The installer ships its own GStreamer next to the engine; it always wins, so the stream does not
            // depend on (or break with) whatever GStreamer version is installed system-wide.
            BundledRoot,
            Environment.GetEnvironmentVariable("GSTREAMER_1_0_ROOT_MSVC_X86_64"),
            Environment.GetEnvironmentVariable("GSTREAMER_1_0_ROOT_MSVC_X86_64", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("GSTREAMER_1_0_ROOT_MSVC_X86_64", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("GSTREAMER_1_0_ROOT_X86_64"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "gstreamer", "1.0", "msvc_x86_64"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "gstreamer", "1.0", "msvc_x86_64"),
            @"C:\gstreamer\1.0\msvc_x86_64",
        ];

        return candidates.FirstOrDefault(c =>
            !string.IsNullOrWhiteSpace(c) && File.Exists(Path.Combine(c, "bin", "gstreamer-1.0-0.dll")));
    }

    private static string BundledRoot => Path.Combine(AppContext.BaseDirectory, "gstreamer");

    private static bool IsBundled(string root)
        => string.Equals(Path.GetFullPath(root), Path.GetFullPath(BundledRoot), StringComparison.OrdinalIgnoreCase);

    /// <summary>Points GStreamer only at the bundled plugins, with its own registry cache in the data folder.</summary>
    private static void UseBundledPlugins(string root)
    {
        Environment.SetEnvironmentVariable("GST_PLUGIN_SYSTEM_PATH_1_0", Path.Combine(root, "lib", "gstreamer-1.0"));
        Environment.SetEnvironmentVariable("GST_PLUGIN_PATH_1_0", null);
        Environment.SetEnvironmentVariable("GST_PLUGIN_PATH", null);
        var scanner = Path.Combine(root, "libexec", "gstreamer-1.0", "gst-plugin-scanner.exe");
        if (File.Exists(scanner)) Environment.SetEnvironmentVariable("GST_PLUGIN_SCANNER_1_0", scanner);
        Environment.SetEnvironmentVariable("GST_REGISTRY_1_0", Path.Combine(ChurchLive.Shared.AppPaths.DataDir, "gstreamer-registry.bin"));
    }

    private static IntPtr ResolveUnix(string name, Assembly assembly, DllImportSearchPath? path)
    {
        var unixName = name switch
        {
            GstLib => "libgstreamer-1.0.so.0",
            GLib => "libglib-2.0.so.0",
            GObject => "libgobject-2.0.so.0",
            _ => null,
        };
        return unixName != null && NativeLibrary.TryLoad(unixName, out var handle) ? handle : IntPtr.Zero;
    }

    public static string Version()
    {
        var p = gst_version_string();
        try { return Marshal.PtrToStringUTF8(p) ?? "?"; }
        finally { g_free(p); }
    }

    /// <summary>True when a GStreamer element factory with this name is installed.</summary>
    public static bool HasElement(string factoryName)
    {
        var f = gst_element_factory_find(factoryName);
        if (f == IntPtr.Zero) return false;
        gst_object_unref(f);
        return true;
    }

    /// <summary>Builds a pipeline from a gst-launch description. Throws with GStreamer's message on failure.</summary>
    public static IntPtr ParseLaunch(string description)
    {
        var pipeline = gst_parse_launch(description, out var error);
        if (error != IntPtr.Zero)
        {
            var msg = ReadGError(error);
            g_error_free(error);
            if (pipeline != IntPtr.Zero) gst_object_unref(pipeline);
            throw new GstException(msg);
        }

        if (pipeline == IntPtr.Zero) throw new GstException("gst_parse_launch returned null");
        return pipeline;
    }

    public static StateChangeReturn SetState(IntPtr element, State state) => gst_element_set_state(element, state);

    public static IntPtr GetBus(IntPtr pipeline) => gst_element_get_bus(pipeline);

    public static IntPtr GetByName(IntPtr bin, string name) => gst_bin_get_by_name(bin, name);

    public static void Unref(IntPtr obj)
    {
        if (obj != IntPtr.Zero) gst_object_unref(obj);
    }

    /// <summary>Waits up to <paramref name="timeout"/> for a bus message of the given types. Caller must call <see cref="UnrefMessage"/>.</summary>
    public static IntPtr PopMessage(IntPtr bus, TimeSpan timeout, MessageType types)
        => gst_bus_timed_pop_filtered(bus, (ulong)timeout.Ticks * 100UL, (uint)types);

    public static MessageType GetMessageType(IntPtr message) => (MessageType)(uint)Marshal.ReadInt32(message, MessageTypeOffset);

    public static IntPtr GetMessageSource(IntPtr message) => Marshal.ReadIntPtr(message, MessageSrcOffset);

    public static void UnrefMessage(IntPtr message) => gst_mini_object_unref(message);

    public static string GetObjectName(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return "";
        var p = gst_object_get_name(obj);
        if (p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUTF8(p) ?? ""; }
        finally { g_free(p); }
    }

    /// <summary>Returns (message, debug info) of an ERROR or WARNING message.</summary>
    public static (string Message, string Debug) ParseErrorOrWarning(IntPtr message, bool isWarning)
    {
        IntPtr error, debug;
        if (isWarning) gst_message_parse_warning(message, out error, out debug);
        else gst_message_parse_error(message, out error, out debug);

        var text = error != IntPtr.Zero ? ReadGError(error) : "";
        var debugText = debug != IntPtr.Zero ? Marshal.PtrToStringUTF8(debug) ?? "" : "";
        if (error != IntPtr.Zero) g_error_free(error);
        if (debug != IntPtr.Zero) g_free(debug);
        return (text, debugText);
    }

    public static (State Old, State New) ParseStateChanged(IntPtr message)
    {
        gst_message_parse_state_changed(message, out var oldState, out var newState, out _);
        return (oldState, newState);
    }

    /// <summary>Connects the "handoff" signal of an identity element to a native callback.</summary>
    public static void ConnectHandoff(IntPtr identity, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback, IntPtr userData)
        => g_signal_connect_data(identity, "handoff", (IntPtr)callback, userData, IntPtr.Zero, 0);

    public static ulong GetBufferSize(IntPtr buffer) => (ulong)gst_buffer_get_size(buffer);

    /// <summary>GstMapInfo (x64 layout); only data and size are read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MapInfo
    {
        public IntPtr Memory;
        public int Flags;
        public IntPtr Data;
        public nuint Size;
        public nuint MaxSize;
        public fixed long UserData[4];
        public fixed long Reserved[4];
    }

    private const int MapRead = 1;

    /// <summary>Maps a buffer for reading and passes its bytes to <paramref name="use"/>. Streaming thread safe.</summary>
    public static void ReadBuffer(IntPtr buffer, object state, delegate*<object, byte*, int, void> use)
    {
        MapInfo info;
        if (gst_buffer_map(buffer, &info, MapRead) == 0) return;
        try
        {
            use(state, (byte*)info.Data, (int)Math.Min(info.Size, int.MaxValue));
        }
        finally
        {
            gst_buffer_unmap(buffer, &info);
        }
    }

    /// <summary>One capture device as GStreamer's device monitor reports it.</summary>
    public sealed record Device(string Name, string? Id, string? Api);

    /// <summary>
    /// Lists devices of one class ("Video/Source" or "Audio/Source"). Probes the hardware, so it can take a second;
    /// never call it on a streaming thread.
    /// </summary>
    public static List<Device> ListDevices(string deviceClass)
    {
        var result = new List<Device>();
        var monitor = gst_device_monitor_new();
        if (monitor == IntPtr.Zero) return result;
        try
        {
            gst_device_monitor_add_filter(monitor, deviceClass, IntPtr.Zero);
            var list = gst_device_monitor_get_devices(monitor);
            for (var node = list; node != IntPtr.Zero; node = Marshal.ReadIntPtr(node, IntPtr.Size))
            {
                var device = Marshal.ReadIntPtr(node);
                try
                {
                    var namePtr = gst_device_get_display_name(device);
                    var name = namePtr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(namePtr) ?? "";
                    if (namePtr != IntPtr.Zero) g_free(namePtr);

                    string? id = null, api = null;
                    var props = gst_device_get_properties(device);
                    if (props != IntPtr.Zero)
                    {
                        id = Marshal.PtrToStringUTF8(gst_structure_get_string(props, "device.id"));
                        api = Marshal.PtrToStringUTF8(gst_structure_get_string(props, "device.api"));
                        gst_structure_free(props);
                    }

                    result.Add(new Device(name, id, api));
                }
                finally
                {
                    gst_object_unref(device);
                }
            }

            if (list != IntPtr.Zero) g_list_free(list);
        }
        finally
        {
            gst_object_unref(monitor);
        }

        return result;
    }

    private static string ReadGError(IntPtr error)
        => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, GErrorMessageOffset)) ?? "unknown GStreamer error";

    // ---------------------------------------------------------------- native imports

    [LibraryImport(GstLib)] private static partial void gst_init(IntPtr argc, IntPtr argv);
    [LibraryImport(GstLib)] private static partial IntPtr gst_version_string();
    [LibraryImport(GstLib, StringMarshalling = StringMarshalling.Utf8)] private static partial IntPtr gst_element_factory_find(string name);
    [LibraryImport(GstLib, StringMarshalling = StringMarshalling.Utf8)] private static partial IntPtr gst_parse_launch(string description, out IntPtr error);
    [LibraryImport(GstLib)] private static partial StateChangeReturn gst_element_set_state(IntPtr element, State state);
    [LibraryImport(GstLib)] private static partial IntPtr gst_element_get_bus(IntPtr element);
    [LibraryImport(GstLib, StringMarshalling = StringMarshalling.Utf8)] private static partial IntPtr gst_bin_get_by_name(IntPtr bin, string name);
    [LibraryImport(GstLib)] private static partial void gst_object_unref(IntPtr obj);
    [LibraryImport(GstLib)] private static partial IntPtr gst_object_get_name(IntPtr obj);
    [LibraryImport(GstLib)] private static partial IntPtr gst_bus_timed_pop_filtered(IntPtr bus, ulong timeoutNs, uint types);
    [LibraryImport(GstLib)] private static partial void gst_mini_object_unref(IntPtr obj);
    [LibraryImport(GstLib)] private static partial void gst_message_parse_error(IntPtr message, out IntPtr error, out IntPtr debug);
    [LibraryImport(GstLib)] private static partial void gst_message_parse_warning(IntPtr message, out IntPtr error, out IntPtr debug);
    [LibraryImport(GstLib)] private static partial void gst_message_parse_state_changed(IntPtr message, out State oldState, out State newState, out State pending);
    [LibraryImport(GstLib)] private static partial nuint gst_buffer_get_size(IntPtr buffer);
    [LibraryImport(GstLib)] private static partial int gst_buffer_map(IntPtr buffer, MapInfo* info, int flags);
    [LibraryImport(GstLib)] private static partial void gst_buffer_unmap(IntPtr buffer, MapInfo* info);
    [LibraryImport(GstLib)] private static partial IntPtr gst_device_monitor_new();
    [LibraryImport(GstLib, StringMarshalling = StringMarshalling.Utf8)] private static partial uint gst_device_monitor_add_filter(IntPtr monitor, string classes, IntPtr caps);
    [LibraryImport(GstLib)] private static partial IntPtr gst_device_monitor_get_devices(IntPtr monitor);
    [LibraryImport(GstLib)] private static partial IntPtr gst_device_get_display_name(IntPtr device);
    [LibraryImport(GstLib)] private static partial IntPtr gst_device_get_properties(IntPtr device);
    [LibraryImport(GstLib, StringMarshalling = StringMarshalling.Utf8)] private static partial IntPtr gst_structure_get_string(IntPtr structure, string field);
    [LibraryImport(GstLib)] private static partial void gst_structure_free(IntPtr structure);
    [LibraryImport(GLib)] private static partial void g_list_free(IntPtr list);
    [LibraryImport(GLib)] private static partial void g_free(IntPtr mem);
    [LibraryImport(GLib)] private static partial void g_error_free(IntPtr error);
    // Returns gulong (32-bit on Windows, 64-bit on Linux); the handler id is not used, so the width does not matter.
    [LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
    private static partial ulong g_signal_connect_data(IntPtr instance, string signal, IntPtr handler, IntPtr data, IntPtr destroyData, int flags);
}

public sealed class GstException(string message) : Exception(message);
