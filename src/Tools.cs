using System;
using System.Collections.Generic;
using System.Text;

namespace SimLinkIO
{
    public static partial class ModIO
    {
        public static class Path
        {
            private static string Slashes(string value)
            {
                if (value == null || value.IndexOf('\0') >= 0) throw new ArgumentException("path");
                return value.Replace('/', '\\');
            }

            public static string Combine(params string[] parts)
            {
                if (parts == null) throw new ArgumentNullException("parts");
                string result = "";
                foreach (string part in parts)
                {
                    string p = Slashes(part);
                    if (p.Length == 0) continue;
                    if (result.Length == 0) { result = p; continue; }
                    if (p[0] == '\\' || p.IndexOf(':') >= 0) throw new ArgumentException("Expected relative child");
                    result = result.TrimEnd('\\') + "\\" + p;
                }
                return result;
            }

            public static string GetDirectoryName(string path)
            {
                string p = Slashes(path);
                int i = p.LastIndexOf('\\');
                if (i < 0 || p == "\\" || (i == 2 && p.Length == 3 && p[1] == ':')) return "";
                if (i == 0 || (i == 2 && p[1] == ':')) ++i;
                return p.Substring(0,i);
            }

            private static int Dot(string p)
            {
                int i = p.LastIndexOf('.');
                return i > p.LastIndexOf('\\') ? i : -1;
            }

            public static string GetExtension(string path)
            {
                string p = Slashes(path);
                int i = Dot(p);
                return i < 0 || i == p.Length-1 ? "" : p.Substring(i);
            }

            public static string ChangeExtension(string path,string extension)
            {
                string p = Slashes(path);
                if (p.Length == 0 || p[p.Length-1] == '\\') throw new ArgumentException("Expected filename");
                int i = Dot(p);
                if (i >= 0) p = p.Substring(0,i);
                if (string.IsNullOrEmpty(extension)) return p;
                if (extension.IndexOfAny("\\/:*?\"<>|\0".ToCharArray()) >= 0) throw new ArgumentException("extension");
                return p + (extension[0] == '.' ? "" : ".") + extension;
            }

            // Do not infer the base directory from the game's working directory.
            public static string GetFullPath(string path)
            {
                string p = Slashes(path);
                if (p.Length < 3 || p[1] != ':' || p[2] != '\\' ||
                    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz".IndexOf(p[0]) < 0)
                    throw new ArgumentException("Expected local absolute path");
                List<string> parts = new List<string>();
                foreach (string s in p.Substring(3).Split('\\'))
                {
                    if (s.Length == 0 || s == ".") continue;
                    if (s == "..")
                    {
                        if (parts.Count == 0) throw new ArgumentException("Above root");
                        parts.RemoveAt(parts.Count-1);
                        continue;
                    }
                    if (s.IndexOfAny(":*?\"<>|".ToCharArray()) >= 0 || s[s.Length-1]=='.' || s[s.Length-1]==' ')
                        throw new ArgumentException("Invalid path component");
                    parts.Add(s);
                }
                return p.Substring(0,3) + string.Join("\\",parts.ToArray());
            }
        }

        private static Request Transfer(Command op,string source,string destination)
        {
            if (string.IsNullOrEmpty(destination) || destination.IndexOf('\0') >= 0)
                return new Request(Result.Invalid);
            if (destination.Length >= 32760) return new Request(Result.TooLarge);
            return Begin(op,source,text:destination);
        }

        public static partial class File
        {
            public static Request GetSize(string path) { return Begin(Command.Size,path); }
            public static Request GetLastWriteTime(string path) { return Begin(Command.Modified,path); }
            public static Request Copy(string source,string destination) { return Transfer(Command.CopyFileOnly,source,destination); }
            public static Request Move(string source,string destination) { return Transfer(Command.MoveFileOnly,source,destination); }
            public static Request ReadAllLines(string path) { return Begin(Command.Lines,path,decode:true); }
            public static Request WriteAllLines(string path,string[] lines) { return SendLines(Command.Write,path,lines); }
            public static Request AppendAllLines(string path,string[] lines) { return SendLines(Command.Append,path,lines); }

            private static Request SendLines(Command op,string path,string[] lines)
            {
                if (lines == null) return new Request(Result.Invalid);
                if (lines.Length > 65536) return new Request(Result.TooLarge);
                var sb = new StringBuilder();
                foreach (string line in lines)
                {
                    if (line != null && line.Length > Bridge.MaxFileBytes - sb.Length - 2)
                        return new Request(Result.TooLarge);
                    sb.Append(line).Append("\r\n");
                }
                return Begin(op,path,text:sb.ToString());
            }
        }

        public static partial class Directory
        {
            public static Request IsEmpty(string path) { return Begin(Command.Empty,path); }
            public static Request Move(string source,string destination) { return Transfer(Command.MoveDir,source,destination); }
            public static Request GetFilesRecursive(string path) { return Begin(Command.Tree,path); }
        }
    }
}
