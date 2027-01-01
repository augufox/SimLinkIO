using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using SimLinkIO;
using F = SimLinkIO.ModIO.File;
using Dir = SimLinkIO.ModIO.Directory;
using P = SimLinkIO.ModIO.Path;

internal static class Check
{
    private static void Require(bool ok, string step)
    {
        if (!ok) throw new Exception(step);
    }

    // The test host plays the part of the game's ASI loader.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string path);

    private static void CheckGameAbi()
    {
        foreach (MethodInfo method in typeof(Bridge).GetMethods(BindingFlags.Static | BindingFlags.NonPublic))
            Require(!method.IsDefined(typeof(DllImportAttribute), false), "Game API uses P/Invoke");
    }

    private static void Run(string sent)
    {
        int id;
        Stopwatch timer = Stopwatch.StartNew();
        Result state;
        do {
            state = Bridge.BeginRoundTrip(sent, out id);
            if (state != Result.Busy) break;
            Thread.Sleep(1);
        } while (timer.ElapsedMilliseconds < 6000);
        Require(state == Result.Success && id > 0, "Start " + state);
        int second;
        Require(Bridge.BeginRoundTrip("other", out second) == Result.Busy && second == 0, "Busy");
        string received;
        Require(Bridge.Poll(id + 1, out received) == Result.Stale, "Wrong id");
        do {
            state = Bridge.Poll(id, out received);
            if (state != Result.Pending) break;
            Thread.Sleep(1);
        } while (timer.ElapsedMilliseconds < 6000);
        Require(state == Result.Success && received == sent, "Round trip " + state);
        Require(Bridge.Poll(id, out received) == Result.Stale, "Second consumption");
    }

    private static Request Finish(Request request, Result expected = Result.Success)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (request.Poll() == Result.Pending && timer.ElapsedMilliseconds < 7000) Thread.Sleep(2);
        Require(request.Status == expected, "Expected " + expected + ", got " + request.Status +
            ", Win32 " + request.NativeError + " at " + new StackTrace(1, true).GetFrame(0));
        return request;
    }

    private static void Finish(Batch batch, Result expected = Result.Success)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (batch.Poll() == Result.Pending && timer.ElapsedMilliseconds < 7000) Thread.Sleep(2);
        Require(batch.Status == expected, "Batch " + batch.Status + " expected " + expected);
    }

    private static void CheckTools(string root)
    {
        string folder=P.Combine(root,"试验");
        string file=P.Combine(folder,"保存.测试.txt");
        Require(P.GetDirectoryName(file)==folder && P.GetExtension(file)==".txt","path split");
        Require(P.ChangeExtension(file,"json")==folder+"\\保存.测试.json","extension");
        Require(P.GetFullPath(root+"/a/.././试验//保存.测试.txt")==file,"normalize");
        Require(P.GetDirectoryName(@"D:\dir")==@"D:\" && P.GetExtension(@"d:\a.b\c")=="","drive");
        bool rejected=false;
        try { P.GetFullPath(@"C:\..\foreign"); } catch(ArgumentException) { rejected=true; }
        Require(rejected,"above root");
        Finish(Dir.Create(folder));
        Require(Finish(Dir.IsEmpty(folder)).IsEmpty,"empty");
        Finish(F.WriteAllLines(file,new[]{"甲","","乙"}));
        Finish(F.AppendAllLines(file,new[]{"丙"}));
        Require(!Finish(Dir.IsEmpty(folder)).IsEmpty,"nonempty");
        Require(string.Join("|",Finish(F.ReadAllLines(file)).Lines)=="甲||乙|丙","line IO");
        Require(Finish(F.GetSize(file)).Size==17,"UTF-8 length");
        Require(Finish(F.GetLastWriteTime(file)).LastWriteTimeUtc==System.IO.File.GetLastWriteTimeUtc(file),"time");
        Finish(F.GetSize(folder),Result.Invalid);
        Finish(F.GetSize(file+".missing"),Result.NotFound);
        string copy=P.Combine(folder,"nested","copy");
        Finish(F.Copy(file,copy));
        Finish(F.WriteAllText(file,"\ufeff1\r2\n3\r\n4"));
        Require(string.Join("|",Finish(F.ReadAllLines(file)).Lines)=="1|2|3|4","mixed line endings");
        Finish(F.Copy(file,copy),Result.AlreadyExists);
        Finish(F.Move(file,copy),Result.AlreadyExists);
        Require(Finish(F.ReadAllText(copy)).Text=="甲\r\n\r\n乙\r\n丙\r\n","copy preserved");
        Finish(F.Copy(file,root+"\\..\\outside"),Result.Invalid);
        Finish(F.Move(file,System.IO.Path.GetTempPath()+"outside.dat"),Result.AccessDenied);
        Finish(F.Move(file,file+".new"));
        Require(!Finish(F.Exists(file)).Exists,"renamed");
        Finish(Dir.Move(folder,folder+"\\child"),Result.Invalid);
        Finish(Dir.Move(folder,folder+"2"));
        string[] names=Finish(Dir.GetFilesRecursive(folder+"2")).Names;
        Require(names.Length==2 && Array.IndexOf(names,@"nested\copy")>=0,"relative names");
        Finish(F.WriteAllLines(copy,new string[0]));
        Require(Finish(F.ReadAllLines(copy)).Lines.Length==0,"empty file");
        Finish(Dir.Delete(folder,true));
        Finish(Dir.Delete(folder+"2",true));
        foreach(string bad in new[]{"","..","A/B","A\\B","C:evil","NUL.ini","COM1","a.","b ","A\0B"})
            Finish(ModIO.System.GetModDataDirectory(bad),Result.Invalid);
        Console.WriteLine("PASS paths, lines, metadata, copy, move, empty, recursion, invalid mod IDs");
    }

    private static void CheckFiles()
    {
        string docs = Finish(ModIO.System.GetDocumentsPath()).Text;
        Require(docs == Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents");
        string temp = Finish(ModIO.System.GetTemporaryPath()).Text;
        Require(temp == System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SimLinkIO"), "Temporary path");
        string root = temp + "\\检查-" + Guid.NewGuid().ToString("N");
        string folder = root + "\\模拟人生3\\繁體與日本語";
        string text = folder + "\\消息一.Json";
        string blob = folder + "\\图像.bin";
        try {
            Require(!Finish(Dir.Exists(root)).Exists, "Fresh tree");
            Finish(Dir.Create(folder));
            CheckTools(root);
            Finish(Dir.Create(folder));
            Require(Finish(Dir.Exists(folder)).Exists && !Finish(F.Exists(folder)).Exists, "File vs folder");
            Require(!Finish(F.Exists(text)).Exists, "Absent");
            Finish(F.ReadAllText(text), Result.NotFound);
            Finish(F.WriteAllText(text, "第一条\r\n"));
            Finish(F.AppendAllText(text, "日本語\0末尾"));
            Require(Finish(F.ReadAllText(text)).Text == "第一条\r\n日本語\0末尾", "Text append");
            Finish(F.WriteAllText(text, "短"));
            Require(System.IO.File.ReadAllText(text) == "短", "Replace");
            using (var locked = System.IO.File.Open(text, System.IO.FileMode.Open,
                System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) {
                Finish(F.ReadAllBytes(text), Result.SharingViolation);
                var failure = F.WriteAllText(text, "must not replace");
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (failure.Poll() == Result.Pending && elapsed.ElapsedMilliseconds < 7000) Thread.Sleep(1);
                Require(failure.Status == Result.SharingViolation || failure.Status == Result.AccessDenied,
                        "Locked replace " + failure.Status);
            }
            Require(Finish(F.ReadAllText(text)).Text == "短", "Original preserved");
            Finish(F.WriteAllText(text, ""));
            Require(Finish(F.ReadAllText(text)).Text == "", "Empty UTF-8");
            Finish(F.CreateNew(blob, new byte[] {0, 0xff, 1}));
            Finish(F.CreateNew(blob, new byte[0]), Result.AlreadyExists);
            Finish(F.AppendAllBytes(blob, new byte[] {2, 0}));
            Require(BitConverter.ToString(Finish(F.ReadAllBytes(blob)).Bytes) == "00-FF-01-02-00", "Binary");
            Finish(F.ReadAllText(blob), Result.BadEncoding);
            Finish(F.WriteAllBytes(blob, new byte[0]));
            Require(Finish(F.ReadAllBytes(blob)).Bytes.Length == 0, "Empty bytes");
            Require(Finish(Dir.GetFiles(folder)).Names.Length == 2, "No leaked temp file");
            Require(Finish(Dir.GetFilesOfType(folder, "json")).Names[0] == "消息一.Json", "Filter");
            Require(Finish(Dir.GetFilesOfTypeContaining(folder, ".JSON", "消息")).Names.Length == 1, "Contains");
            Require(Finish(Dir.GetFilesOfTypeContaining(folder, ".json", "zzz")).Names.Length == 0, "Empty filter");
            Require(Finish(Dir.GetFolders(root)).Names[0] == "模拟人生3", "Folders");
            Require(F.GetFilename(text) == "消息一.Json" && F.GetFilenameWithoutExtension(text) == "消息一", "Filename");
            string[] paths = {text, blob};
            Finish(F.WriteAllTexts(paths, new string[] {"一", "二"}));
            Batch read = F.ReadAllTexts(paths);
            Finish(read);
            Require(read.Items[0].Text == "一" && read.Items[1].Text == "二", "Batch text");
            Finish(F.WriteAllBytes(paths, new byte[][] {new byte[]{9}, new byte[]{8}}));
            Batch binary = F.ReadAllBytes(paths);
            Finish(binary);
            Require(binary.Items[0].Bytes[0] == 9 && binary.Items[1].Bytes[0] == 8, "Batch bytes");
            Batch partial = F.ReadAllTexts(new string[]{text, root + "\\missing", blob});
            Finish(partial, Result.NotFound);
            Require(partial.Items[0].Status == Result.Success && partial.Items[2] == null, "Stop at error");
            Finish(F.WriteAllTexts(paths, new string[]{"only"}), Result.Invalid);
            Finish(Dir.DeleteDirectory(folder), Result.NotEmpty);
            Finish(F.DeleteFile(blob));
            Finish(F.Delete(blob), Result.NotFound);
            Finish(F.Delete(text));
            Finish(Dir.Delete(folder));
            Finish(F.WriteAllText(root + "\\..\\outside", "no"), Result.Invalid);
            Finish(F.ReadAllText("relative.txt"), Result.Invalid);
            Finish(F.ReadAllText(root + "\0"), Result.Invalid);
            Finish(F.ReadAllBytes(docs + "\\forbidden"), Result.AccessDenied);
            Finish(Dir.Delete(temp, true), Result.AccessDenied);
            string deep = root + "\\" + new string('長', 145) + "\\" + new string('名', 140) + "\\a.bin";
            byte[] max = new byte[Bridge.MaxFileBytes];
            max[max.Length-1] = 123;
            Finish(F.WriteAllBytes(deep, max));
            byte[] copy = Finish(F.ReadAllBytes(deep)).Bytes;
            Require(copy.Length == max.Length && copy[copy.Length-1] == 123, "Large file and long path");
            Finish(F.WriteAllBytes(deep, new byte[Bridge.MaxFileBytes+1]), Result.TooLarge);
            Finish(F.AppendAllBytes(deep, new byte[]{0}));
            Finish(F.ReadAllBytes(deep), Result.TooLarge);
            Finish(Dir.GetUserModFolderPath(root), Result.PathUnavailable);
            Finish(Dir.Create(root + "\\Mods\\Packages"));
            Finish(F.WriteAllText(root + "\\Mods\\Resource.cfg", "Priority 500"));
            Require(Finish(Dir.GetUserModFolderPath(root)).Text == root + "\\Mods", "Explicit game root");
            Request detected = Dir.UserModDirectory;
            Stopwatch discovery = Stopwatch.StartNew();
            while (detected.Poll() == Result.Pending && discovery.ElapsedMilliseconds < 6000) Thread.Sleep(2);
            Require(detected.Status == Result.Success || detected.Status == Result.AmbiguousPath ||
                    detected.Status == Result.PathUnavailable || detected.Status == Result.NotFound, "Discovery");
            Console.WriteLine("Mods discovery: " + detected.Status);
            Finish(Dir.Delete(root, true));
            Require(!Finish(Dir.Exists(root)).Exists, "Delete tree");
        } finally {
            if (System.IO.Directory.Exists(root)) Console.WriteLine("Retained failed test: " + root);
        }
        Console.WriteLine("PASS isolated files, directories, paths, UTF-8, atomic replace, batches, 8 MiB boundary");
    }

    private static int Main(string[] args)
    {
        try {
            Require(IntPtr.Size == 4, "Expected x86");
            CheckGameAbi();
            if (args.Length != 0 && args[0] == "missing") {
                Require(Bridge.Ping() == Result.Pending, "Missing ASI");
                Require(ModIO.System.GetTemporaryPath().Status == Result.NotReady, "Unconfirmed handshake");
                Require(SessionIO.Directory.GameUserDirectory == "" && SessionIO.LastError == Result.NotReady,
                        "Session path without ASI");
                Require(!SessionIO.File.WriteAllText("C:\\never.txt", "x") && SessionIO.Failures == 2 && SessionIO.Writes == 0,
                        "Session write without ASI");
                int ignored;
                Require(Bridge.BeginRoundTrip("wait", out ignored) == Result.Pending && ignored == 0, "Early submission");
                Console.WriteLine("PASS missing ASI returns immediately");
                return 0;
            }
            if (args.Length != 0 && args[0] == "late")
                Require(Bridge.Ping() == Result.Pending, "Late load");
            Require(LoadLibraryW(System.IO.Path.GetFullPath("SimLinkIO.asi")) != IntPtr.Zero, "Loader failed");
            if (args.Length == 0) Thread.Sleep(150);
            Stopwatch timer = Stopwatch.StartNew();
            Result status;
            do {
                status = Bridge.Ping();
                if (status != Result.Pending) break;
                Thread.Sleep(10);
            } while (timer.ElapsedMilliseconds < 5000);
            Require(status == Result.Success, "Ping " + status);
            int id;
            Require(Bridge.BeginRoundTrip("", out id) == Result.Invalid, "Empty");
            Require(Bridge.BeginRoundTrip(new string('界', 1366), out id) == Result.Invalid, "UTF-8 overflow");
            Require(Bridge.BeginRoundTrip("discard", out id) == Result.Success, "Cancel start");
            Bridge.Cancel(id);
            string value;
            Require(Bridge.Poll(id, out value) == Result.Stale, "Cancelled");
            Run("中文路径｜模擬市民3｜日本語\r\n\0abc");
            Run(new string('a', Bridge.MaxBytes));
            CheckFiles();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SimLinkIO", Guid.NewGuid().ToString("N"));
            string file = dir + "\\模拟测试.json";
            timer.Restart();
            Require(SessionIO.Directory.Create(dir) && SessionIO.Directory.Exists(dir), "Session directory");
            Require(!SessionIO.File.Exists(file) && SessionIO.File.ReadAllText(file) == "", "Missing");
            for (int i = 0; i < 32; ++i) {
                string payload = i == 0 ? new string('测', 1000000) : "测试" + i;
                Require(SessionIO.File.WriteAllText(file, payload) && SessionIO.File.Exists(file), "Session write");
                Require(SessionIO.File.ReadAllText(file) == payload, "Session read");
            }
            // Appending goes on after the file has outgrown a single request.
            for (int i = 0; i < 3; ++i) Require(SessionIO.File.AppendAllText(file, new string('续', 1000000)), "Session append");
            Require(new System.IO.FileInfo(file).Length == 9000008, "Session append length");
            Require(SessionIO.File.DeleteFile(file) && !SessionIO.File.Exists(file), "Session delete");
            Require(SessionIO.Failures == 0 && SessionIO.Writes == 35 && SessionIO.Reads == 32, "Session stats");
            // The synchronous path must agree with the asynchronous one, including its failure.
            Request home = ModIO.System.GetGameUserDirectory();
            while (home.Poll() == Result.Pending) Thread.Sleep(2);
            string folder = SessionIO.Directory.GameUserDirectory;
            Require(home.Status == Result.Success ? folder == home.Text
                    : folder == "" && SessionIO.LastError == home.Status, "Session user directory " + home.Status);
            System.IO.Directory.Delete(dir);
            Console.WriteLine("PASS session adapter 105 operations including a 9 MB file in " + timer.ElapsedMilliseconds + " ms");
            for (int i = 0; i < 64; ++i) Run("第" + i.ToString() + "次");
            Console.WriteLine("PASS x86 consumer, Ping, 66 round trips, boundaries, busy, cancellation, stale IDs");
            return 0;
        }
        catch (Exception ex) {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
