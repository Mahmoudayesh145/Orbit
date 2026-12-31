using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Ensures only one OrbitLauncher instance runs per Windows user session and notifies
    /// the active instance to reveal/toggle the launcher if launched again.
    /// </summary>
    public sealed class SingleInstanceService : IDisposable
    {
        private const string MutexName = "Local\\OrbitLauncher_SingleInstance_4B71E";
        private const string PipeName = "OrbitLauncher_ActivatePipe_4B71E";

        private Mutex _mutex;
        private CancellationTokenSource _cts;
        private bool _ownsMutex;

        public event Action ActivationRequested;

        public bool TryAcquireOrNotifyExisting()
        {
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            _ownsMutex = createdNew;

            if (createdNew)
            {
                StartServer();
                return true;
            }

            // If another instance is alive, notify it cleanly.
            if (NotifyExistingInstance())
            {
                return false;
            }

            // Handle rapid restart where previous process is still tearing down or terminated abruptly.
            try
            {
                if (_mutex.WaitOne(800, false))
                {
                    _ownsMutex = true;
                    StartServer();
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
                StartServer();
                return true;
            }

            return false;
        }

        private void StartServer()
        {
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;

            Task.Run(delegate
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous))
                        {
                            IAsyncResult ar = server.BeginWaitForConnection(null, null);
                            WaitHandle.WaitAny(new WaitHandle[] { ar.AsyncWaitHandle, token.WaitHandle });
                            if (token.IsCancellationRequested) break;

                            server.EndWaitForConnection(ar);
                            using (StreamReader reader = new StreamReader(server))
                            {
                                string cmd = reader.ReadLine();
                                if (cmd == "ACTIVATE")
                                {
                                    Action handler = ActivationRequested;
                                    if (handler != null) handler();
                                }
                            }
                        }
                    }
                    catch
                    {
                        if (token.IsCancellationRequested) break;
                        Thread.Sleep(200);
                    }
                }
            }, token);
        }

        private static bool NotifyExistingInstance()
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(600);
                    using (StreamWriter writer = new StreamWriter(client))
                    {
                        writer.WriteLine("ACTIVATE");
                        writer.Flush();
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }

            if (_mutex != null)
            {
                if (_ownsMutex)
                {
                    try { _mutex.ReleaseMutex(); } catch { }
                }
                _mutex.Dispose();
                _mutex = null;
            }
        }
    }
}
