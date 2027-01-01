<h1 align="center">SimLink IO</h1>

<p align="center">《模拟人生 3》脚本模组的文件读写组件</p>

<p align="center"><b>中文</b> | <a href="README.en.md">English</a></p>

<p align="center">
  <a href="#优势">优势</a> ·
  <a href="#功能">功能</a> ·
  <a href="#安装">安装</a> ·
  <a href="#在模组中使用">在模组中使用</a> ·
  <a href="sdk/README.md">开发说明</a>
</p>

> [!WARNING]
> **这是测试版，仍需要测试。** 目前的游戏内测试都在作者的一台电脑上完成，长时间游玩和多个模组同时使用的情况尚未验证。使用前请备份存档，欢迎[反馈测试结果](#反馈)。

## 简介

《模拟人生 3》的脚本环境没有提供普通的文件读写功能。SimLink IO 为脚本模组补充这项功能，用于读写文件、管理文件夹和查询游戏目录。

- **组成**：`SimLinkIO.package` 向脚本模组提供接口，`SimLinkIO.asi` 在游戏进程的独立线程中完成读写。
- **适用对象**：需要保存设置、导出数据或与外部程序交换文件的脚本模组。
- **使用情况**：[SimLink](https://github.com/augufox/SimLink) 从 v3.0 起使用它完成游戏内的全部文件读写。

设计受 S3SE 和 S3IO 启发，代码独立编写。

## 优势

| 优势 | 说明 |
| --- | --- |
| **无需设置启动延迟** | 脚本和 ASI 不分先后，任意一方先启动都能连接。ASI 在前 5 分钟每秒查找一次，之后每 5 秒查找一次，连接后停止 |
| **减少对游戏的阻塞** | 异步接口提交后立即返回。同步接口每次最多等待 150 毫秒，追加写入最多等待 1.5 秒 |
| **请求互不干扰** | 每个请求有独立编号。上一个请求未完成时，新请求返回 `Busy`，不会覆盖它；超时或取消后的结果也不会混入新请求 |
| **错误原因明确** | 22 种失败原因各有结果码，并提供 Windows 错误码。读取失败不会当作文件不存在 |
| **支持多语言路径** | 路径和文本均使用 Unicode，并支持超过 260 个字符的长路径 |
| **覆盖写入保留原文件** | 先写入临时文件，完成后再替换。写入失败时，原文件保持不变 |
| **自动识别游戏目录** | 不依赖游戏语言。找到多个可能的目录时返回错误，不猜测写入位置 |
| **限制读写范围** | 只能读写指定的数据目录，不能读取或修改存档等其他文件 |

## 功能

`ModIO` 提供 50 个方法，文件操作均为异步。`SessionIO` 另有 9 个常用的同步接口。

| 类别 | 功能 |
| --- | --- |
| **读写文件** | 读取、覆盖写入、追加和新建，支持 UTF-8 文本、按行文本和二进制数据 |
| **批量读写** | 一次提交最多 256 个文件，逐个处理并保留各自的结果 |
| **管理文件** | 检查是否存在，复制、移动、改名和删除，查询大小和修改时间 |
| **管理文件夹** | 创建、移动和删除，检查是否为空，列出文件和子文件夹，按扩展名或文件名筛选，递归列出 |
| **查询目录** | 游戏用户目录、安装目录、`Mods`、`Packages`、`Saves` 和 `CurrentGame.sims3`，以及文档和临时目录 |
| **模组数据目录** | 按模组 ID 创建并复用独立目录，适合保存设置 |
| **处理路径** | 合并和标准化路径，获取上级目录和扩展名，更改扩展名 |

## 限制

- 单次读写最多 8 MiB，各模组共用一个通道，同一时间处理一个请求。
- 只支持本机磁盘上的绝对路径。可读写的目录见[开发说明](sdk/README.md)。
- 自动识别只检查“文档\Electronic Arts”。其中有两套带存档的游戏目录时，无法自动选择。
- 追加、批量写入和递归删除中途失败时，已完成的部分不会撤销。
- 只提供文件功能，不包含 S3SE 的音频播放、加载程序集等功能。依赖 S3SE 或 S3IO 的模组仍需要安装对应的组件。
- 仅支持 Windows 版游戏。

## 安装

只有在其他模组要求 SimLink IO 时才需要安装。SimLink v3.0 的发布包已包含这两个文件，无需重复下载。

1. 确认游戏安装目录的 `Game\Bin` 中已有 ASI 加载器，例如 `ddraw.dll`。如果没有，请先安装 [Ultimate ASI Loader](https://github.com/ThirteenAG/Ultimate-ASI-Loader) 的 Win32 版。已有加载器时不要覆盖。
2. 将 [`dist/SimLinkIO.asi`](dist/SimLinkIO.asi) 放入 `Game\Bin`。
3. 将 [`dist/SimLinkIO.package`](dist/SimLinkIO.package) 放入 `文档\Electronic Arts\The Sims 3\Mods\Packages`。`The Sims 3` 文件夹的名称会随游戏语言变化。
4. 删除 `The Sims 3` 文件夹中的 `scriptCache.package`，然后启动游戏。

两个文件必须来自同一版本，更新时需要一起替换。

## 在模组中使用

编译时引用 [`sdk/FoxSimLinkIO.dll`](sdk/FoxSimLinkIO.dll)，不要将它打包进自己的模组。所有模组共用玩家安装的 `SimLinkIO.package`。

```csharp
using SimLinkIO;

private Request folder;

// 世界载入后调用一次
void Start()
{
    folder = ModIO.System.GetModDataDirectory("作者名.模组名");
}

// 由游戏任务或闹钟定期调用
void OnTick()
{
    if (folder == null || folder.Poll() == Result.Pending) return;
    if (folder.Status == Result.Success)
    {
        string path = ModIO.Path.Combine(folder.Text, "settings.json");
        SessionIO.File.WriteAllText(path, "{}");
    }
    folder = null;
}
```

`SessionIO` 沿用了 S3SE 常用的方法名，已有代码迁移时改动较少。完整接口和注意事项见[开发说明](sdk/README.md)。

## 测试情况

测试环境为 Windows 11 和 Steam 版 1.67.2。

| 项目 | 结果 |
| --- | --- |
| 自动检查，在游戏外的 32 位程序中运行 | 通过。包括缺少 ASI、两种加载顺序、多语言路径和长路径、文件被占用、8 MiB 边界，以及 35 种目录情况 |
| 游戏内压力测试，2026-12-29 的早期版本 | 通过。10 分钟内完成 2,144 次操作，读写约 45 MB，平均 4.1 毫秒，最长 34 毫秒，没有失败 |
| 切换世界，2026-12-29 的早期版本 | 通过。包括普通城镇、返回主菜单后载入大学存档、启动游戏后直接载入大学存档，以及从大学返回家乡 |
| SimLink v3.0 | 2026-12-31 在作者的电脑上使用，没有记录到读写失败 |
| 复制、移动、按行读写和递归列出 | 已通过自动检查，游戏内未测试 |
| 长时间游玩和对帧数的影响 | 未测试 |
| 不同作者的多个模组同时使用 | 未测试 |
| 其他电脑和游戏版本 | 缺少测试数据 |

## 反馈

请在 [Issues](https://github.com/augufox/SimLinkIO/issues) 中反馈，正常使用的结果同样有帮助。请尽量注明：

- 游戏版本和来源，例如 Steam 或 EA App
- Windows 版本、游戏语言和用户目录的文件夹名称
- 使用 SimLink IO 的模组，以及已安装的其他 ASI 插件
- 模组开发者请提供 `Result` 结果码和 `NativeError`

## 从源码构建

需要准备：

- Visual Studio 的 C++ 生成工具（x86）和 .NET Framework 4
- [s3pe](https://sourceforge.net/projects/sims3tools/) 附带的 s3pi 库
- 从自己的游戏中导出的 `mscorlib` 和 `SimIFace` 程序集，仓库不包含游戏文件

```powershell
./build.ps1 -GameRefs <程序集文件夹> -S3pi <s3pe 文件夹>
```

脚本会编译并运行全部自动检查，通过后才更新 `dist` 和 `sdk` 中的文件。

## 致谢

- **Battery**（[ModTheSims 主页](https://modthesims.info/m/2614633)）制作了 [S3SE（Sims 3 Script Extender）](https://modthesims.info/showthread.php?t=655277)，为脚本模组提供文件读写等扩展功能。SimLink IO 的同步接口沿用了它的常用方法名。
- [**@brando130**](https://github.com/brando130) 制作了 [S3IO](https://github.com/brando130/S3IO)，通过持续查找共享缓冲区建立连接，无需设置启动延迟。SimLink IO 采用了相同的思路，并参考了它的接口命名。

SimLink IO 不包含 S3SE 或 S3IO 的代码和文件，两个项目的权利归各自作者所有。

## 授权

- 可以免费使用、修改和转载，也可以在自己的模组中引用。
- 转载或发布修改版时，请保留作者信息和 LICENSE 文件。
- 禁止售卖，包括改名后售卖。

完整条款见 [LICENSE](LICENSE)，由 MIT 许可证和 Commons Clause 禁止售卖条款组成。
