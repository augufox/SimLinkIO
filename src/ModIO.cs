using System;
using System.Collections.Generic;
using System.Text;

namespace SimLinkIO
{
    internal enum Command
    {
        Probe = 0, FileExists, Read, Write, Append, DeleteFile, DirExists, CreateDir,
        RemoveDir, RemoveTree, Files, Folders, Documents, Mods, Temporary, CreateFile,
        UserRoot, InstallRoot, Packages, Saves, CurrentGame,
        ModData, Size, Modified, CopyFileOnly, MoveFileOnly, MoveDir, Empty, Tree, Lines
    }

    // Poll from a simulator task or alarm. Poll never waits for the native thread.
    public sealed class Request
    {
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly Command command;
        private readonly string extension, contains;
        private int id;
        public Result Status { get; private set; }
        public int NativeError { get; private set; }
        public bool Exists { get; private set; }
        public byte[] Bytes { get; private set; }
        public string Text { get; private set; }
        public string[] Names { get; private set; }
        public string[] Lines { get; private set; }
        public long Size { get; private set; }
        public DateTime LastWriteTimeUtc { get; private set; }
        public bool IsEmpty { get; private set; }
        internal Request(Result result) { Status = result; }
        private readonly bool asText;

        internal Request(Command op, string path, byte[] bytes, string text, bool decode,
                         string filter, string fragment)
        {
            command = op;
            extension = filter;
            contains = fragment;
            asText = decode;
            Status = Result.Invalid;
            if (path == null || path.IndexOf('\0') >= 0) return;
            if ((op == Command.Write || op == Command.Append || op == Command.CreateFile)
                && bytes == null && text == null) return;
            try
            {
                if (path.Length > Bridge.MaxPathBytes || Utf8.GetByteCount(path) > Bridge.MaxPathBytes ||
                    (text != null && (text.Length > Bridge.MaxFileBytes || Utf8.GetByteCount(text) > Bridge.MaxFileBytes)))
                {
                    Status = Result.TooLarge;
                    return;
                }
                byte[] payload = text != null ? Utf8.GetBytes(text) : (bytes ?? new byte[0]);
                Result result = Bridge.Submit(op, Utf8.GetBytes(path), payload, out id);
                // No ID means the request was never accepted. Do not retry a write implicitly.
                Status = result == Result.Success ? Result.Pending :
                         result == Result.Pending ? Result.NotReady : result;
            }
            catch (ArgumentException) { Status = Result.BadEncoding; }
        }

        public Result Poll()
        {
            if (Status != Result.Pending) return Status;
            byte[] data;
            int error;
            Status = Bridge.Receive(id, out data, out error);
            NativeError = error;
            if (Status != Result.Success) return Status;
            try
            {
                if (command == Command.Size || command == Command.Modified)
                {
                    if (data.Length != 8) return Status = Result.Invalid;
                    long number = BitConverter.ToInt64(data, 0);
                    if (command == Command.Size) Size = number;
                    else LastWriteTimeUtc = DateTime.FromFileTimeUtc(number);
                }
                else if (command == Command.Empty)
                {
                    if (data.Length != 1) return Status = Result.Invalid;
                    IsEmpty = data[0] != 0;
                }
                else if (command == Command.FileExists || command == Command.DirExists)
                {
                    if (data.Length != 1) return Status = Result.Invalid;
                    Exists = data[0] != 0;
                }
                else if (command == Command.Files || command == Command.Folders || command == Command.Tree)
                {
                    List<string> names = new List<string>();
                    foreach (string name in Utf8.GetString(data).Split('\0'))
                    {
                        if (name.Length == 0) continue;
                        if (!string.IsNullOrEmpty(extension) &&
                            !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrEmpty(contains) &&
                            name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        names.Add(name);
                    }
                    Names = names.ToArray();
                }
                else if (asText)
                {
                    Text = Utf8.GetString(data);
                    if (Text.Length > 0 && Text[0] == '\uFEFF') Text = Text.Substring(1);
                    if (command == Command.Lines)
                    {
                        List<string> lines = new List<string>();
                        int first = 0;
                        for (int i = 0; i < Text.Length; ++i)
                        {
                            if (Text[i] != '\r' && Text[i] != '\n') continue;
                            if (lines.Count >= 65536) return Status = Result.TooLarge;
                            lines.Add(Text.Substring(first, i - first));
                            if (Text[i] == '\r' && i+1 < Text.Length && Text[i+1] == '\n') ++i;
                            first = i+1;
                        }
                        if (first < Text.Length) lines.Add(Text.Substring(first));
                        if (lines.Count > 65536) return Status = Result.TooLarge;
                        Lines = lines.ToArray();
                        Text = null;
                    }
                }
                else if (command == Command.Read) Bytes = data;
            }
            catch (ArgumentException) { Status = Result.BadEncoding; }
            return Status;
        }

        public void Cancel()
        {
            if (Status != Result.Pending) return;
            Bridge.Cancel(id);
            Status = Result.Cancelled;
        }
    }

    // A batch submits one item at a time. Completed items keep their own outcome.
    public sealed class Batch
    {
        private readonly string[] paths;
        private readonly byte[][] bytes;
        private readonly string[] texts;
        private readonly bool decode;
        private int index;
        public Request[] Items { get; private set; }
        public Result Status { get; private set; }

        internal Batch(string[] names, byte[][] blobs, string[] strings, bool asText)
        {
            if (names == null || names.Length > 256 ||
                (blobs != null && blobs.Length != names.Length) ||
                (strings != null && strings.Length != names.Length))
            {
                Status = Result.Invalid;
                return;
            }
            paths = (string[])names.Clone();
            bytes = blobs == null ? null : (byte[][])blobs.Clone();
            texts = strings == null ? null : (string[])strings.Clone();
            decode = asText;
            Items = new Request[paths.Length];
            Poll();
        }

        public Result Poll()
        {
            if (Status != Result.Pending) return Status;
            if (index == paths.Length) return Status = Result.Success;
            if (Items[index] == null)
            {
                if (bytes != null) Items[index] = ModIO.File.WriteAllBytes(paths[index], bytes[index]);
                else if (texts != null) Items[index] = ModIO.File.WriteAllText(paths[index], texts[index]);
                else Items[index] = decode ? ModIO.File.ReadAllText(paths[index]) : ModIO.File.ReadAllBytes(paths[index]);
            }
            Result item = Items[index].Poll();
            if (item != Result.Success) return Status = item;
            ++index;
            return Status = index == paths.Length ? Result.Success : Result.Pending;
        }

        public void Cancel()
        {
            if (Status != Result.Pending) return;
            if (Items[index] != null) Items[index].Cancel();
            Status = Result.Cancelled;
        }
    }

    public static partial class ModIO
    {
        public static Result Initialize() { return Bridge.Ping(); }
        public static bool IsConnected { get { return Bridge.Ping() == Result.Success; } }

        private static Request Begin(Command op, string path, byte[] bytes = null, string text = null,
                                     bool decode = false, string extension = null, string contains = null)
        {
            return new Request(op, path, bytes, text, decode, extension, contains);
        }

        public static partial class File
        {
            public static Request Exists(string path) { return Begin(Command.FileExists, path); }
            public static Request ReadAllBytes(string path) { return Begin(Command.Read, path); }
            public static Request ReadAllText(string path) { return Begin(Command.Read, path, decode: true); }
            public static Request WriteAllBytes(string path, byte[] data) { return Begin(Command.Write, path, data); }
            public static Request WriteAllText(string path, string text) { return Begin(Command.Write, path, text: text); }
            public static Request CreateNew(string path, byte[] data) { return Begin(Command.CreateFile, path, data); }
            public static Request AppendAllBytes(string path, byte[] data) { return Begin(Command.Append, path, data); }
            public static Request AppendAllText(string path, string text) { return Begin(Command.Append, path, text: text); }
            public static Request Delete(string path) { return Begin(Command.DeleteFile, path); }
            public static Request DeleteFile(string path) { return Delete(path); }

            public static string GetFilename(string path)
            {
                if (string.IsNullOrEmpty(path)) return "";
                return path.Substring(path.LastIndexOfAny(new char[] { '\\', '/', ':' }) + 1);
            }

            public static string GetFilenameWithoutExtension(string path)
            {
                string name = GetFilename(path);
                int dot = name.LastIndexOf('.');
                return dot < 0 ? name : name.Substring(0, dot);
            }

            public static Batch ReadAllTexts(string[] paths) { return new Batch(paths, null, null, true); }
            public static Batch ReadAllBytes(string[] paths) { return new Batch(paths, null, null, false); }
            public static Batch WriteAllTexts(string[] paths, string[] texts)
            {
                return new Batch(texts == null ? null : paths, null, texts, false);
            }
            public static Batch WriteAllBytes(string[] paths, byte[][] bytes)
            {
                return new Batch(bytes == null ? null : paths, bytes, null, false);
            }
        }

        public static partial class Directory
        {
            public static Request Exists(string path) { return Begin(Command.DirExists, path); }
            public static Request Create(string path) { return Begin(Command.CreateDir, path); }
            public static Request Delete(string path, bool recursive = false)
            {
                return Begin(recursive ? Command.RemoveTree : Command.RemoveDir, path);
            }
            public static Request DeleteDirectory(string path) { return Delete(path); }
            public static Request GetFiles(string path) { return Begin(Command.Files, path); }
            public static Request GetDirectories(string path) { return Begin(Command.Folders, path); }
            public static Request GetFolders(string path) { return GetDirectories(path); }
            public static Request GetFilesOfType(string path, string extension)
            {
                return GetFilesOfTypeContaining(path, extension, null);
            }
            public static Request GetFilesOfTypeContaining(string path, string extension, string fragment)
            {
                if (!string.IsNullOrEmpty(extension) && extension[0] != '.') extension = "." + extension;
                return Begin(Command.Files, path, extension: extension, contains: fragment);
            }
            public static Request UserModDirectory { get { return GetUserModFolderPath(); } }
            public static Request GetUserModFolderPath() { return Begin(Command.Mods, "", decode: true); }
            public static Request GetUserModFolderPath(string gameRoot) { return Begin(Command.Mods, gameRoot, decode: true); }
            public static Request GetPackagesDirectory() { return Begin(Command.Packages, "", decode: true); }
            public static Request GetSavesDirectory() { return Begin(Command.Saves, "", decode: true); }
            public static Request GetCurrentGameDirectory() { return Begin(Command.CurrentGame, "", decode: true); }
        }

        public static partial class System
        {
            public static Request GetModDataDirectory(string modId) { return Begin(Command.ModData, modId, decode: true); }
            public static Request GetDocumentsPath() { return Begin(Command.Documents, "", decode: true); }
            public static Request GetGameUserDirectory() { return Begin(Command.UserRoot, "", decode: true); }
            public static Request GetGameInstallDirectory() { return Begin(Command.InstallRoot, "", decode: true); }
            public static Request GetTemporaryPath() { return Begin(Command.Temporary, "", decode: true); }
        }
    }
}
