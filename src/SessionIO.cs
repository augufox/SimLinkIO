using System;

namespace SimLinkIO
{
    // Synchronous layer for callers which need the result before returning to TS3.
    // A call waits at most 150 ms, an append 1.5 s. Failures counts errors, LastError keeps the latest one.
    public static class SessionIO
    {
        public static int Writes, Reads, Failures;
        public static Result LastError;

        private static Request Finish(Request request, bool allowMissing = false, int patience = 1)
        {
            long start = DateTime.UtcNow.Ticks;
            Result state;
            int checks = 0;
            while ((state = request.Poll()) == Result.Pending)
            {
                if (++checks >= 250000 * patience || DateTime.UtcNow.Ticks - start >= 1500000L * patience)
                {
                    request.Cancel();
                    state = Result.TimedOut;
                    break;
                }
            }
            if (state == Result.Success) return request;
            if (allowMissing && state == Result.NotFound) return null;
            ++Failures;
            LastError = state;
            // Do not turn unavailable data into a missing file or an empty outbox.
            throw new InvalidOperationException("SimLink IO " + state.ToString());
        }

        public static class File
        {
            public static bool Exists(string path) { return Finish(ModIO.File.Exists(path)).Exists; }
            public static string ReadAllText(string path)
            {
                Request read = Finish(ModIO.File.ReadAllText(path), true);
                if (read == null) return "";
                ++Reads;
                return read.Text;
            }
            public static bool WriteAllText(string path, string value)
            {
                try { Finish(ModIO.File.WriteAllText(path, value)); }
                catch (InvalidOperationException) { return false; }
                ++Writes;
                return true;
            }
            // False does not prove the text is absent: a timed-out append may still land. Retrying
            // can then repeat it, so wait longer for the real result and only append to files
            // whose reader drops repeated text.
            public static bool AppendAllText(string path, string value)
            {
                try { Finish(ModIO.File.AppendAllText(path, value), patience: 10); }
                catch (InvalidOperationException) { return false; }
                ++Writes;
                return true;
            }
            public static bool DeleteFile(string path)
            {
                try { Finish(ModIO.File.Delete(path)); return true; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public static class Directory
        {
            public static bool Exists(string path) { return Finish(ModIO.Directory.Exists(path)).Exists; }
            public static bool Create(string path)
            {
                try { Finish(ModIO.Directory.Create(path)); return true; }
                catch (InvalidOperationException) { return false; }
            }
            // Both paths are "" when unknown. LastError tells a missing connection from an
            // ambiguous or absent game folder. Never replace "" with a guessed folder.
            public static string GameUserDirectory { get { return Text(ModIO.System.GetGameUserDirectory()); } }
            public static string UserModDirectory { get { return Text(ModIO.Directory.GetUserModFolderPath()); } }
            private static string Text(Request request)
            {
                try { return Finish(request).Text; }
                catch (InvalidOperationException) { return ""; }
            }
        }
    }
}
