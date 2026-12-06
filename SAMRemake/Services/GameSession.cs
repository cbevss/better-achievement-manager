using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using SAMRemake.Worker;

namespace SAMRemake.Services
{
    /// <summary>UI-side handle to one game's helper process.</summary>
    public sealed class GameSession : IDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _stdin;
        private readonly Dispatcher _dispatcher;
        private bool _disposed;

        public uint AppId { get; }
        public event Action<WorkerMessage> MessageReceived;
        public event Action Exited;

        private GameSession(uint appId, Process process, Dispatcher dispatcher)
        {
            AppId = appId;
            _process = process;
            _dispatcher = dispatcher;
            _stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        }

        public static GameSession Start(uint appId, Dispatcher dispatcher)
        {
            var info = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath,
                Arguments = "--worker " + appId.ToString(CultureInfo.InvariantCulture),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            var process = Process.Start(info) ?? throw new InvalidOperationException("Couldn't start the helper process.");
            var session = new GameSession(appId, process, dispatcher);
            Task.Run(session.ReadLoop);
            return session;
        }

        private async Task ReadLoop()
        {
            try
            {
                string line;
                while ((line = await _process.StandardOutput.ReadLineAsync()) != null)
                {
                    WorkerMessage message;
                    try
                    {
                        message = JsonSerializer.Deserialize<WorkerMessage>(line, ProtocolJson.Options);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }
                    if (message != null)
                    {
                        _ = _dispatcher.BeginInvoke(() =>
                        {
                            if (_disposed == false)
                            {
                                MessageReceived?.Invoke(message);
                            }
                        });
                    }
                }
            }
            catch (Exception)
            {
            }
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed == false)
                {
                    Exited?.Invoke();
                }
            });
        }

        public void Send(WorkerCommand command)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                _stdin.WriteLine(JsonSerializer.Serialize(command, ProtocolJson.Options));
            }
            catch (IOException)
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            Send(new WorkerCommand { Cmd = "quit" });
            _disposed = true;
            try
            {
                _stdin.Dispose();
                if (_process.WaitForExit(1500) == false)
                {
                    _process.Kill();
                }
            }
            catch (Exception)
            {
            }
            _process.Dispose();
        }
    }
}
