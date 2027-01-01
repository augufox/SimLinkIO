# SimLink IO 开发说明

**中文** | [English](README.en.md)

编译时引用 `FoxSimLinkIO.dll`，不要把它打进自己的 package。玩家需要安装同版本的 `SimLinkIO.asi`（游戏的 `Game\Bin`）和 `SimLinkIO.package`（`Mods\Packages`）。连接在脚本加载时由 package 自动发起，正式版不弹通知，出错时由调用方提示玩家。

## 调用方式

引用 `using SimLinkIO;`。在加载完成后的任务中调用 `ModIO.Initialize()`，收到 `Success` 后才提交。握手为 `Pending` 时让出游戏线程，在后续回调中有限次检查。未握手的请求返回 `NotReady`，不会排队。

```csharp
private Request read;

void StartRead(string absolutePath)
{
    if (read == null && ModIO.IsConnected)
        read = ModIO.File.ReadAllText(absolutePath);
}

// 由已有的游戏任务或闹钟每次调用一次
void OnTick()
{
    if (read == null) return;
    Result status = read.Poll();
    if (status == Result.Pending) return;
    Request finished = read;
    read = null;
    // Success 时取 finished.Text，失败时检查 status 和 finished.NativeError
}
```

异步接口不要在游戏线程循环等待。跨世界或卸载时取消未完成的请求并清空引用。各 Mod 共用一个通道，忙时返回 `Busy`，调用方自行决定是否稍后重试。超时阈值为 5 秒，已完成但未取走的结果在提交满 60 秒后可由新请求回收。取消或超时只结束等待，写入仍可能生效，追加前应核对业务 ID，避免重复。

## 同步接口

必须在当前调用内拿到结果时，使用 `SessionIO`。单次最多等待 150 毫秒，追加最多等待 1.5 秒，会占用游戏线程，适合少量小文件。它也可以直接替换 S3SE 的同名方法。

| S3SE | SessionIO | 失败时 |
|---|---|---|
| File.Exists、Directory.Exists | 同名 | 抛出 InvalidOperationException，不会误报成文件不存在 |
| File.ReadAllText | 同名 | 文件不存在返回空串，其他错误抛出异常 |
| File.WriteAllText、File.DeleteFile、Directory.Create | 同名 | 返回 false |
| Directory.UserModDirectory | 同名，返回 Mods 目录 | 返回空串 |
| 无 | File.AppendAllText，把文本加到文件末尾，不读取原内容 | 返回 false |
| 无 | Directory.GameUserDirectory，返回游戏用户目录 | 返回空串 |

`SessionIO.LastError` 保存最近一次错误，`Failures` 为累计次数。未连接时立即返回 `NotReady`，不会等待。返回空串时不要自行猜测目录。超时不代表写入已撤销。追加返回 false 后再重试，可能写入两次，只适合读取方会去掉重复内容的文件。

## 自动识别游戏目录

扫描文档下 Electronic Arts 的直接子目录，不限定语言。自动候选必须具备 Mods/Packages 和 Mods/Resource.cfg，并且有 CurrentGame.sims3 目录或 Saves 直接子目录中以 .sims3 结尾的存档目录。两个条件满足一个即可。不会读取存档内容、检查特定 Mod 文件或查找 Mod 生成的数据。候选冲突或同一 Mods 的其他入口留有部分游戏痕迹时返回 AmbiguousPath。缺少识别依据时返回 PathUnavailable。

## 每个 Mod 的数据目录

在世界载入且 IO 握手成功后申请目录。使用稳定的作者名和模组名，避免不同作者恰好使用同一个 ID。以下回调由调用者定期触发，提交后要持续取回结果。

```csharp
private Request folder;
private string settings;

void StartSettings()
{
    if (folder == null && settings == null)
        folder = ModIO.System.GetModDataDirectory("Fox.天气");
}

void OnSettingsTick()
{
    if (folder == null || folder.Poll() == Result.Pending) return;
    if (folder.Status == Result.Success)
        settings = ModIO.Path.Combine(folder.Text, "settings.json");
    // Busy 可稍后重试。AmbiguousPath 时不要猜测写入位置。
    folder = null;
}
```

成功后目录为 `<游戏用户目录>\SimLinkIO\Fox.天气`，自动创建并复用。目录按游戏用户目录和 ID 划分，同一用户目录中的所有存档共享。卸载世界时取消未完成的请求并清空引用。需要按存档分开保存时，请由调用方再建子目录。

ID 只能是一段文件夹名，长度 1 至 128 个 UTF-16 代码单元。禁止路径分隔符、控制字符、Windows 文件名禁用字符、波浪号、首尾空格或点，以及系统保留设备名。Windows 通常忽略大小写。不同 ID 可以存放同名文件，使用相同 ID 的调用方会共享同一个目录。此机制用于组织文件，不验证调用方身份，也不提供进程内访问隔离。

## 接口速查

| 入口 | 方法 | 成功后取值 |
|---|---|---|
| ModIO.File | Exists、ReadAllText、ReadAllBytes | Exists、Text、Bytes |
| ModIO.File | WriteAllText、WriteAllBytes、AppendAllText、AppendAllBytes、CreateNew、Delete、DeleteFile | Status，CreateNew 接收字节且拒绝覆盖 |
| ModIO.File | ReadAllTexts、WriteAllTexts、ReadAllBytes 和 WriteAllBytes 的路径数组重载 | Batch.Items 按输入顺序取值 |
| ModIO.File | GetFilename、GetFilenameWithoutExtension | 直接返回字符串 |
| ModIO.Directory | Exists、Create、Delete、DeleteDirectory | Exists 或 Status，Delete 第二参数 true 才递归 |
| ModIO.Directory | GetFiles、GetDirectories、GetFolders、GetFilesOfType、GetFilesOfTypeContaining | Names，仅当前层名称，扩展名和子串忽略大小写 |
| ModIO.Directory | GetUserModFolderPath、UserModDirectory | Text，多处有效时返回 AmbiguousPath，可传游戏文档根目录给方法指定 |
| ModIO.System | GetDocumentsPath、GetTemporaryPath | Text，临时目录为系统临时目录下的 SimLinkIO |
| ModIO.System | GetGameUserDirectory、GetGameInstallDirectory | Text，分别为用户数据根目录和包含 Game 子目录的安装根目录 |
| ModIO.Directory | GetPackagesDirectory、GetSavesDirectory、GetCurrentGameDirectory | Text，分别为 Mods 下的 Packages、用户目录下的 Saves 和 CurrentGame.sims3 |
| ModIO.System | GetModDataDirectory(modId) | Text，自动创建或复用 Mod 数据目录 |
| ModIO.Path | Combine、GetDirectoryName、GetExtension、ChangeExtension、GetFullPath | 直接返回字符串，不访问磁盘 |
| ModIO.File | GetSize、GetLastWriteTime | Size 为字节数，LastWriteTimeUtc 为 UTC 时间 |
| ModIO.File | Copy、Move | Status，目标已存在时拒绝覆盖 |
| ModIO.File | ReadAllLines、WriteAllLines、AppendAllLines | 读取取 Lines，写入取 Status |
| ModIO.Directory | IsEmpty、Move、GetFilesRecursive | 分别取 IsEmpty、Status、Names |

Combine 的后续参数使用相对路径。GetFullPath 只标准化本地盘符绝对路径，折叠点段，不解析目录链接。非法路径可能抛出 ArgumentException。GetExtension 保留前导点。ChangeExtension 只改变字符串，传空扩展名可去掉后缀。

Copy 沿用 8 MiB 单次限制，可自动创建目标父目录。文件和目录 Move 用于同卷移动或改名，需事先创建父目录。按行操作最多 65,536 行，读取识别 CRLF、LF 和 CR，写入时每项末尾补 CRLF。递归枚举返回相对查询目录的文件路径，跳过重解析点，超过 16,384 项或遍历深度超过 64 时返回 TooLarge。

路径接口均返回 Request，成功后取 Text。安装根目录要求当前进程位于 Game/Bin 且文件名为 TS3W.exe 或 TS3.exe。其余游戏路径使用逻辑 Mods 入口，保留目录链接。候选冲突返回 AmbiguousPath，缺失的子目录不会自动创建。CurrentGame.sims3 是运行中的工作目录。

文本使用 UTF-8，读取时去掉开头的 BOM。单次数据上限 8 MiB，批量最多 256 项，逐项 Poll 推进，首个错误即停止，已完成项保留，未提交项为 null。覆盖写入先写同目录临时文件再替换。追加、批量与递归删除均无整体回滚。

仅用本机盘符绝对路径。先用 Directory.Create 创建所需目录。允许读写的根目录为临时目录和文档目录下各自的 SimLinkIO，以及文档目录下 `Electronic Arts/<游戏目录>/SimLinkIO` 和 `Electronic Arts/<游戏目录>/TownChronicle`。各 Mod 应使用独立子目录。禁止删除根目录，拒绝数据根及其下的重解析点。存在性查询和 Mods 定位不授予读写权限。
