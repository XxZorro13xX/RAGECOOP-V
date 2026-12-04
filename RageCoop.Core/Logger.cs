using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace RageCoop.Core
{
    /// <summary>
    /// 
    /// </summary>
    public class Logger : IDisposable
    {

        /// <summary>
        /// 0:Trace, 1:Debug, 2:Info, 3:Warning, 4:Error
        /// </summary>
        public int LogLevel = 0;
        /// <summary>
        /// Name of this logger
        /// </summary>
        public string Name { get; set; }
        /// <summary>
        /// Path to log file.
        /// </summary>
        public string LogPath;
        /// <summary>
        /// Whether to flush messages to console instead of log file
        /// </summary>
        public bool UseConsole = false;
        private StreamWriter logWriter;

        private string Buffer = "";
        private readonly Thread LoggerThread;
        private bool Stopping = false;
        private readonly bool FlushImmediately;

        internal Logger(bool flushImmediately = false, bool overwrite = true)
        {
            FlushImmediately = flushImmediately;
            if (File.Exists(LogPath) && overwrite) { File.Delete(LogPath); }
            Name = Process.GetCurrentProcess().Id.ToString();
            if (!flushImmediately)
            {
                LoggerThread = new Thread(() =>
                  {
                      // v4.1: always wait for the log path and drop the old
                      // file once. The old if (!UseConsole) gate skipped
                      // this for the server (UseConsole=true), so its old
                      // log was never cleared — and, with the old Flush,
                      // never written at all.
                      while (LogPath == default)
                      {
                          Thread.Sleep(100);
                      }
                      if (File.Exists(LogPath) && overwrite) { File.Delete(LogPath); }
                      while (!Stopping)
                      {
                          Flush();
                          Thread.Sleep(1000);
                      }
                      Flush();
                  });
                LoggerThread.Start();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        public void Info(string message)
        {
            if (LogLevel > 2) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [INF] {1}", Date(), message, Name);

                Buffer += msg + "\r\n";
            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        public void Warning(string message)
        {
            if (LogLevel > 3) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [WRN] {1}", Date(), message, Name);

                Buffer += msg + "\r\n";

            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        public void Error(string message)
        {
            if (LogLevel > 4) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [ERR] {1}", Date(), message, Name);

                Buffer += msg + "\r\n";
            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        /// <param name="error"></param>
        public void Error(string message, Exception error)
        {
            if (LogLevel > 4) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [ERR] {1}:{3}", Date(), message, Name, error.Message);
                Buffer += msg + "\r\n";
                Trace(error.ToString());

            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="ex"></param>
        public void Error(Exception ex)
        {
            if (LogLevel > 4) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [ERR] {1}", Date(), "\r\n" + ex.Message, Name);
                Buffer += msg + "\r\n";
                Trace(ex.ToString());
            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        public void Debug(string message)
        {

            if (LogLevel > 1) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [DBG] {1}", Date(), message, Name);

                Buffer += msg + "\r\n";
            }
            if (FlushImmediately)
            {
                Flush();
            }
        }
        /// <summary>
        /// 
        /// </summary>
        /// <param name="message"></param>
        public void Trace(string message)
        {
            if (LogLevel > 0) { return; }
            lock (Buffer)
            {
                string msg = string.Format("[{0}][{2}] [TRC] {1}", Date(), message, Name);

                Buffer += msg + "\r\n";
            }
            if (FlushImmediately)
            {
                Flush();
            }
        }

        private string Date()
        {
            return DateTime.Now.ToString();
        }
        /// <summary>
        /// 
        /// </summary>
        public void Flush()
        {
            lock (Buffer)
            {
                if (Buffer != "")
                {
                    // v4.1: console AND file are independent, not either/or.
                    // The server logs to both (UseConsole=true + LogPath
                    // set); the client logs to the file only
                    // (UseConsole=false). The old either/or meant the
                    // server never wrote its log file.
                    string pending = Buffer;
                    Buffer = "";
                    if (UseConsole)
                    {
                        Console.Write(pending);
                    }
                    if (LogPath != default)
                    {
                        try
                        {
                            logWriter = new StreamWriter(LogPath, true, Encoding.UTF8);
                            logWriter.Write(pending);
                            logWriter.Close();
                        }
                        catch
                        {
                            // File write failed: re-queue for the next
                            // flush, unless the console already showed
                            // these lines (then they are not lost, just
                            // not in the file — and re-queueing would
                            // print them to the console twice).
                            if (!UseConsole)
                            {
                                Buffer = pending + Buffer;
                            }
                        }
                    }
                }

            }
        }
        /// <summary>
        /// Stop backdround thread and flush all pending messages.
        /// </summary>
        public void Dispose()
        {
            Stopping = true;
            LoggerThread?.Join();
        }
    }
}
