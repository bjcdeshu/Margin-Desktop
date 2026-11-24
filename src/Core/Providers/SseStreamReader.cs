using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MarginDesktop.Core
{
    public sealed class SseFrame
    {
        public string EventName { get; set; }
        public string Data { get; set; }
    }

    public sealed class SseStreamSummary
    {
        public bool SawDone { get; set; }
        public int FrameCount { get; set; }
    }

    public static class SseStreamReader
    {
        public static async Task<SseStreamSummary> ReadAsync(
            Stream responseStream,
            Func<SseFrame, bool> onFrameReturnTrueToStop,
            CancellationToken callerToken,
            int idleTimeoutMs = 45000)
        {
            var summary = new SseStreamSummary();
            string currentEvent = "";
            var dataLines = new List<string>();

            using (var reader = new StreamReader(responseStream, Encoding.UTF8, false, 1024, true))
            {
                while (true)
                {
                    callerToken.ThrowIfCancellationRequested();
                    string line = await ReadLineWithIdleTimeoutAsync(reader, callerToken, idleTimeoutMs).ConfigureAwait(false);
                    if (line == null)
                    {
                        if (dataLines.Count > 0)
                        {
                            DispatchFrame(ref currentEvent, dataLines, summary, onFrameReturnTrueToStop);
                        }
                        break;
                    }

                    if (line.Length == 0)
                    {
                        if (dataLines.Count > 0 || currentEvent.Length > 0)
                        {
                            bool stop = DispatchFrame(ref currentEvent, dataLines, summary, onFrameReturnTrueToStop);
                            if (stop)
                            {
                                break;
                            }
                        }
                        continue;
                    }

                    if (line[0] == ':')
                    {
                        continue;
                    }

                    int colonIdx = line.IndexOf(':');
                    string field;
                    string val;
                    if (colonIdx < 0)
                    {
                        field = line;
                        val = "";
                    }
                    else
                    {
                        field = line.Substring(0, colonIdx);
                        val = line.Substring(colonIdx + 1);
                        if (val.Length > 0 && val[0] == ' ')
                        {
                            val = val.Substring(1);
                        }
                    }

                    if (field == "event")
                    {
                        currentEvent = val;
                    }
                    else if (field == "data")
                    {
                        dataLines.Add(val);
                    }
                }
            }

            return summary;
        }

        private static bool DispatchFrame(
            ref string currentEvent,
            List<string> dataLines,
            SseStreamSummary summary,
            Func<SseFrame, bool> onFrameReturnTrueToStop)
        {
            string joined = string.Join("\n", dataLines.ToArray());
            string ev = currentEvent;
            dataLines.Clear();
            currentEvent = "";

            if (joined.Trim() == "[DONE]")
            {
                summary.SawDone = true;
                return true;
            }

            summary.FrameCount++;
            if (onFrameReturnTrueToStop != null)
            {
                return onFrameReturnTrueToStop(new SseFrame { EventName = ev, Data = joined });
            }
            return false;
        }

        private static async Task<string> ReadLineWithIdleTimeoutAsync(
            StreamReader reader,
            CancellationToken callerToken,
            int idleTimeoutMs)
        {
            if (idleTimeoutMs <= 0)
            {
                return await reader.ReadLineAsync().ConfigureAwait(false);
            }

            Task<string> readTask = reader.ReadLineAsync();
            if (readTask.IsCompleted)
            {
                return await readTask.ConfigureAwait(false);
            }

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken))
            {
                Task delayTask = Task.Delay(idleTimeoutMs, timeoutCts.Token);
                Task completed = await Task.WhenAny(readTask, delayTask).ConfigureAwait(false);
                if (completed == readTask)
                {
                    timeoutCts.Cancel();
                    return await readTask.ConfigureAwait(false);
                }
                callerToken.ThrowIfCancellationRequested();
                throw new TimeoutException(string.Format("SSE stream idle timeout ({0}ms).", idleTimeoutMs));
            }
        }
    }
}
