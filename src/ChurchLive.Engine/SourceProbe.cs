using Serilog;

namespace ChurchLive.Engine;

/// <summary>
/// Runs a throw-away GStreamer pipeline (source ! fakesink with num-buffers) and reports whether the
/// source delivered data before the timeout. Used to check capture devices without touching the live stream.
/// </summary>
internal static class SourceProbe
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);

    /// <summary>Returns null when the source works, otherwise a short reason. Never throws.</summary>
    public static string? Run(string description, TimeSpan timeout)
    {
        IntPtr pipeline;
        try
        {
            pipeline = Gst.ParseLaunch(description);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }

        var bus = Gst.GetBus(pipeline);
        try
        {
            if (Gst.SetState(pipeline, Gst.State.Playing) == Gst.StateChangeReturn.Failure)
            {
                return ReadError(bus, TimeSpan.FromMilliseconds(300)) ?? "zariadenie sa nedá otvoriť";
            }

            var msg = Gst.PopMessage(bus, timeout, Gst.MessageType.Error | Gst.MessageType.Eos);
            if (msg == IntPtr.Zero) return "zariadenie neposiela dáta";
            try
            {
                if (Gst.GetMessageType(msg) == Gst.MessageType.Eos) return null;
                var (text, _) = Gst.ParseErrorOrWarning(msg, isWarning: false);
                return text;
            }
            finally
            {
                Gst.UnrefMessage(msg);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Source probe crashed");
            return ex.Message;
        }
        finally
        {
            Gst.SetState(pipeline, Gst.State.Null);
            Gst.Unref(bus);
            Gst.Unref(pipeline);
        }
    }

    private static string? ReadError(IntPtr bus, TimeSpan timeout)
    {
        var msg = Gst.PopMessage(bus, timeout, Gst.MessageType.Error);
        if (msg == IntPtr.Zero) return null;
        try
        {
            return Gst.ParseErrorOrWarning(msg, isWarning: false).Message;
        }
        finally
        {
            Gst.UnrefMessage(msg);
        }
    }
}
