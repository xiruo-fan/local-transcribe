# 本地转录 · Local Transcribe

适用于 Windows 的中文音视频转录工具。界面支持拖入多个文件、查看进度和停止转录。每段录屏导出一份 SRT 字幕和一份带时间戳的 TXT。模型就绪后，文件只在本机处理。

## 构建与启动

需要 Windows x64、Windows 自带的 .NET Framework C# 编译器，以及带 `whisper` 滤镜的 FFmpeg。FFmpeg 和 ffprobe 必须来自同一个构建，可以放进项目的 `bin` 目录，也可以使用已加入 PATH 的版本。本机通过 WinGet 安装的 Gyan FFmpeg 完整版也可识别。可用以下命令检查所安装的版本。

```powershell
ffmpeg -hide_banner -h filter=whisper
```

在项目目录打开 PowerShell，构建程序并准备模型。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\setup-model.ps1
.\LocalTranscribe.exe
```

模型约 190 MB，首次下载需要联网，脚本会校验 SHA-256。已有同一模型时，可以通过 `.\setup-model.ps1 -LocalModel '模型的本地路径'` 复用。模型来自 [whisper.cpp 模型仓库](https://huggingface.co/ggerganov/whisper.cpp)。

## 使用

1. 把 MP4、MKV、MP3、WAV 等音视频拖进窗口，或点「添加音视频」多选。
2. 可更改字幕保存目录，默认是程序旁的 `字幕` 文件夹。
3. 点击「开始转录」。队列依次处理文件。某个文件失败时可双击该行查看原因。
4. 完成后点击「打开输出目录」，也可以双击已完成的文件查看 TXT。同名输出已存在时，新文件会添加编号。

自动转录可能误识别专业术语、多人说话和背景音乐。程序沿用 Whisper small 的中文识别设置。

## 源码

- `src/App.cs` 包含 Windows Forms 界面和任务队列。
- `src/Transcription.cs` 负责调用 FFmpeg、读取时间戳和导出字幕。
- `build.ps1` 构建独立的 Windows 可执行文件。
- `setup-model.ps1` 下载或复制模型并验证完整性。
