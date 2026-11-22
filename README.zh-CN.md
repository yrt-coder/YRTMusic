<div align="center">
  <img src="docs/images/logo.png" width="84" height="84" alt="YRT 音乐图标">
  <h1>YRT 音乐</h1>
  <p>在 Windows 上播放本地音乐、搜索歌曲、查看同步歌词和观看 MV。</p>
  <p><a href="README.md">English</a> · <strong>简体中文</strong></p>
  <p><strong><a href="https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-Setup-v1.4.0-x64.exe">下载 Windows x64 版</a></strong> · <a href="#下载">全部下载</a> · <a href="CHANGELOG.md">更新记录</a> · <a href="#从源码构建">从源码构建</a></p>
</div>

![YRT 音乐深色界面正在播放本地曲库中的演示歌曲](docs/images/yrt-music-v1.4.0-hero.webp)

## 下载

**v1.4.0** · 2026 年 11 月 22 日（北京时间）

| 下载 | 用途 |
| --- | --- |
| [Windows x64 安装包](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-Setup-v1.4.0-x64.exe) | 安装给当前 Windows 用户。 |
| [Windows x64 便携 ZIP](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-v1.4.0-x64.zip) | 解压完整目录，双击运行 **YRTMusic.exe**。 |
| [源码 ZIP](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-v1.4.0-Source.zip) | 应用源码、原始图稿、构建脚本和许可证。 |
| [SHA-256 校验文件](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/SHA256SUMS.txt) | 核对下载文件的完整性。 |

适用于 Windows 10 1809 或更高版本及 Windows 11，需 .NET Framework 4.8。 [v1.4.0 发布说明](https://github.com/yrt-coder/YRTMusic/releases/tag/v1.4.0)

## 功能

- **曲库与播放。** 导入本地音乐，管理播放队列、喜欢、最近播放和自建歌单。
- **同步歌词。** 当前歌词跟随播放高亮，悬停显示时间，点击有时间轴的歌词可跳转。
- **搜索与 MV。** 搜索歌曲海和 YouTube。在应用内用 YouTube 控件观看允许嵌入的 MV。歌曲海没有在线音源时，会尝试同曲可用的公开试听。
- **下载与缓存。** 在设置中选择 MP3、FLAC、WAV、M4A、AAC 或 OGG。MP3 支持恒定和可变码率。下载文件和播放缓存分别存放。
- **Windows 操作。** 支持托盘、任务栏预览播放控制和全局快捷键。设置页分为七类，内容区滚动条跟随主题。

![当前歌词随歌曲进度高亮](docs/images/yrt-music-v1.4.0-lyrics.webp)

![YRT 音乐设置页的七个分类](docs/images/yrt-music-v1.4.0-settings.webp)

## 开始使用

1. 运行安装包，或解压便携包后打开 **YRTMusic.exe**。
2. 在「本地和下载」导入已有音乐，或在搜索栏切换来源。
3. 开始播放后点击底栏封面，即可查看歌曲可用的同步歌词。

## 从源码构建

在 Windows 上解压源码和同版本便携 ZIP。使用便携版的 **Components** 目录作为构建依赖。

~~~powershell
$components = (Resolve-Path '../portable/Components').Path
powershell.exe -ExecutionPolicy Bypass -File .\build.ps1 -OutputDirectory .\Build -TargetArchitecture x64 -BrowserComponentDirectory "$components\Browser" -YouTubeComponentDirectory "$components\YouTube"
~~~

示例假设便携 ZIP 解压到了相邻的 **portable** 文件夹。组件清单和各自许可证在其中的 **Components** 目录。

## 反馈与许可

欢迎在 [GitHub Issues](https://github.com/yrt-coder/YRTMusic/issues) 提交问题，请附程序版本和复现步骤。

YRT 音乐使用 [MIT 许可证](LICENSE)。随附组件按各自许可证分发。
