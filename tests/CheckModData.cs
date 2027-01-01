using System;
using System.IO;
using System.Threading;
using SimLinkIO;
using F = SimLinkIO.ModIO.File;
using D = SimLinkIO.ModIO.Directory;

class CheckModData
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr LoadLibraryW(string path);
    static void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
    static Request Done(Request r, Result expected=Result.Success)
    {
        for(int i=0;i<3500 && r.Poll()==Result.Pending;++i) Thread.Sleep(2);
        Check(r.Status==expected,"Expected "+expected+" got "+r.Status+" win32="+r.NativeError);
        return r;
    }
    static void Main()
    {
        Check(LoadLibraryW(Path.GetFullPath("SimLinkIO.asi"))!=IntPtr.Zero,"load");
        for(int i=0;i<500 && Bridge.Ping()==Result.Pending;++i)Thread.Sleep(10);
        string docs=Path.GetFullPath("Documents");
        Check(Done(ModIO.System.GetDocumentsPath()).Text==docs,"must use test fixture");
        string ea=Path.Combine(docs,"Electronic Arts");
        string root=Path.Combine(ea,"自定义游戏目录");
        Directory.CreateDirectory(ea);
        Done(ModIO.System.GetModDataDirectory("NoGame"),Result.PathUnavailable);
        Check(SessionIO.Directory.GameUserDirectory=="" && SessionIO.LastError==Result.PathUnavailable,"no game");
        foreach(string name in new[]{"自定义游戏目录","second"}){
            string other=Path.Combine(ea,name);
            Directory.CreateDirectory(Path.Combine(other,"Mods","Packages"));
            File.WriteAllText(Path.Combine(other,"Mods","Resource.cfg"),"Priority 500");
            Directory.CreateDirectory(Path.Combine(other,"CurrentGame.sims3"));
            if(name=="second"){
                Done(ModIO.System.GetModDataDirectory("Ambiguous"),Result.AmbiguousPath);
                Check(!Directory.Exists(Path.Combine(root,"SimLinkIO","Ambiguous")),"ambiguous write");
                Check(SessionIO.Directory.GameUserDirectory=="" && SessionIO.LastError==Result.AmbiguousPath,"ambiguous game");
                break;
            }
            string a=Done(ModIO.System.GetModDataDirectory("Fox.天气")).Text;
            string b=Done(ModIO.System.GetModDataDirectory("Other.天气")).Text;
            Check(a==Path.Combine(root,"SimLinkIO","Fox.天气") && b==Path.Combine(root,"SimLinkIO","Other.天气"),"roots");
            Check(Directory.Exists(a) && Directory.Exists(b),"created");
            Done(F.WriteAllText(a+"\\settings.json","A"));
            Done(F.WriteAllText(b+"\\settings.json","B"));
            Check(Done(ModIO.System.GetModDataDirectory("Fox.天气")).Text==a,"reuse");
            Check(Done(F.ReadAllText(a+"\\settings.json")).Text=="A" &&
                  Done(F.ReadAllText(b+"\\settings.json")).Text=="B","separate files");
            Done(ModIO.System.GetModDataDirectory("Linked"),Result.AccessDenied);
            Done(F.Copy(a+"\\settings.json",a+"\\link\\copy"),Result.AccessDenied);
            Check(Done(D.GetFilesRecursive(a)).Names.Length==1,"junction excluded");
            Check(!Directory.Exists(Path.Combine(root,"TownChronicle")),"no business dependency");
            Check(SessionIO.Directory.GameUserDirectory==root,"session user directory");
            string save=Path.Combine(root,"TownChronicle","0123456789abcdef__世界");
            Check(SessionIO.Directory.Create(save) && SessionIO.File.WriteAllText(save+"\\fox_game_clock.json","{}") &&
                  SessionIO.File.ReadAllText(save+"\\fox_game_clock.json")=="{}","session save folder");
        }
        Console.WriteLine("PASS mod directories, independent same-name files, reuse, junctions, missing & ambiguous game");
    }
}
