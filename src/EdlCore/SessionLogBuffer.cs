using System;
using System.Collections.Generic;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Bounded in-memory ring for the current local session: user-facing UI log lines
    /// and raw tool communication lines. Used solely by the offline EDL log export;
    /// nothing here leaves the machine.
    /// </summary>
    public sealed record SessionLogEntry(DateTimeOffset Timestamp, string Channel, string Level, string Message);

    public static class SessionLogBuffer
    {
        private const int Capacity = 2000;
        private static readonly object Gate = new();
        private static readonly Queue<SessionLogEntry> UiEntries = new();
        private static readonly Queue<string> CommLines = new();

        public static void RecordUi(string channel, string level, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            lock (Gate)
            {
                UiEntries.Enqueue(new SessionLogEntry(DateTimeOffset.Now, channel ?? "", level ?? "", message));
                while (UiEntries.Count > Capacity) UiEntries.Dequeue();
            }
        }

        public static void RecordComm(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (Gate)
            {
                CommLines.Enqueue(line.TrimEnd());
                while (CommLines.Count > Capacity) CommLines.Dequeue();
            }
        }

        public static IReadOnlyList<SessionLogEntry> SnapshotUi()
        {
            lock (Gate) return UiEntries.ToArray();
        }

        public static IReadOnlyList<string> SnapshotComm()
        {
            lock (Gate) return CommLines.ToArray();
        }

        public static void Clear()
        {
            lock (Gate)
            {
                UiEntries.Clear();
                CommLines.Clear();
            }
        }
    }
}
