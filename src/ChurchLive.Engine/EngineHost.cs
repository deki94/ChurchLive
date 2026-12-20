using System.IO.Pipes;
using ChurchLive.Shared;
using Serilog;

namespace ChurchLive.Engine;

/// <summary>
/// Serves the named pipe for the UI. The UI may connect, disconnect, crash or restart at any time;
/// the stream keeps running regardless. Status is pushed every second and doubles as heartbeat.
/// </summary>
internal sealed class EngineHost(StreamSession session)
{
    public async Task RunAsync(CancellationToken ct)
    {
        using var resumeTimer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        _ = Task.Run(async () =>
        {
            while (await resumeTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (session.WantsStreaming) ResumeState.Write(true);
            }
        }, ct);

        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(IpcNames.EnginePipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                Log.Information("UI connected");
                await using var channel = new JsonLineChannel(pipe);
                pipe = null; // owned by channel now
                await ServeClientAsync(channel, ct).ConfigureAwait(false);
                Log.Information("UI disconnected");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Pipe session failed");
                await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                if (pipe != null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ServeClientAsync(JsonLineChannel channel, CancellationToken ct)
    {
        using var clientCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        void OnStatus(SessionStatus s) => _ = SendStatusAsync(channel, s, clientCts.Token);
        session.StatusChanged += OnStatus;
        try
        {
            var heartbeat = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                do
                {
                    await SendStatusAsync(channel, session.Status, clientCts.Token).ConfigureAwait(false);
                } while (await timer.WaitForNextTickAsync(clientCts.Token).ConfigureAwait(false));
            }, clientCts.Token);

            while (!clientCts.IsCancellationRequested)
            {
                var msg = await channel.ReadAsync(clientCts.Token).ConfigureAwait(false);
                if (msg is null) break;
                HandleCommand(msg);
            }

            await clientCts.CancelAsync().ConfigureAwait(false);
            try { await heartbeat.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        finally
        {
            session.StatusChanged -= OnStatus;
        }
    }

    private void HandleCommand(IpcMessage msg)
    {
        switch (msg.Type)
        {
            case IpcMessage.StreamStart:
                Log.Information("Command: start stream");
                ResumeState.Write(true);
                session.Start();
                break;
            case IpcMessage.StreamStop:
                Log.Information("Command: stop stream");
                ResumeState.Write(false);
                // Stop blocks until the pipeline is down; keep the pipe responsive meanwhile.
                _ = Task.Run(session.Stop);
                break;
            default:
                Log.Warning("Unknown command {Type}", msg.Type);
                break;
        }
    }

    private static async Task SendStatusAsync(JsonLineChannel channel, SessionStatus s, CancellationToken ct)
    {
        try
        {
            await channel.WriteAsync(new IpcMessage
            {
                Type = IpcMessage.Status,
                State = s.State,
                WantsStreaming = s.WantsStreaming,
                Encoder = s.Encoder,
                VideoSource = s.VideoSource,
                AudioSource = s.AudioSource,
                Message = s.Message,
                LiveSince = s.LiveSince,
                ReconnectAttempt = s.ReconnectAttempt,
                BitrateKbps = s.BitrateKbps,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception) when (ct.IsCancellationRequested || !channel.IsConnected)
        {
            // UI went away; the read loop notices and ends the session.
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Status send failed");
        }
    }
}
