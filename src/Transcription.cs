using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualBasic;

internal sealed class Transcription
{
    internal static readonly string AppFolder = AppDomain.CurrentDomain.BaseDirectory;
    internal static readonly string DefaultOutput = Path.Combine(AppFolder, "字幕");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex Cue = new Regex(
        @"(?ms)^\d+\r?\n(?<start>\d{2,}:\d{2}:\d{2},\d{3}) --> (?<end>\d{2,}:\d{2}:\d{2},\d{3})\r?\n(?<text>.*?)(?=\r?\n\r?\n|\z)");
    private static readonly Regex Noise = new Regex(
        @"^[（(]?\s*字幕(?:制作)?\s*[:：]|请不吝.{0,10}(订阅|点赞|按赞)|^谢谢大家收看.{0,12}(订阅|点赞|按赞)|^[（(]?(音乐|掌声|空白|静音|请请请)[）)]?[。！!]?$");

    internal sealed class Status
    {
        internal double Position;
        internal double Duration;
        internal string Speed;
    }

    internal sealed class Output
    {
        internal string Srt;
        internal int Count;
    }

    internal static string FindEngine()
    {
        var folders = new List<string> { Path.Combine(AppFolder, "bin") };
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        folders.AddRange(path.Split(';').Select(x => x.Trim().Trim('"')).Where(x => x.Length > 0));
        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WinGet\Packages");
        var packages = ListDirectories(winget, "Gyan.FFmpeg_*");
        foreach (string package in packages)
        {
            folders.AddRange(ListDirectories(package, "ffmpeg-*").Select(x => Path.Combine(x, "bin")));
            folders.Add(Path.Combine(package, "bin"));
        }
        folders.Add(Path.Combine(Path.GetDirectoryName(winget), "Links"));

        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Path.IsPathRooted(folder)) continue;
            var ffmpeg = Path.Combine(folder, "ffmpeg.exe");
            var ffprobe = Path.Combine(folder, "ffprobe.exe");
            if (!File.Exists(ffmpeg) || !File.Exists(ffprobe)) continue;
            try
            {
                string help = Run(ffmpeg, AppFolder, new[] { "-hide_banner", "-h", "filter=whisper" },
                    CancellationToken.None, null);
                if (help.Contains("Transcribe audio using whisper.cpp")) return folder;
            }
            catch (Exception ex)
            {
                if (!(ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)) throw;
            }
        }
        throw new InvalidOperationException("找不到支持 Whisper 的 FFmpeg。请将支持 whisper 滤镜的 ffmpeg.exe 和 ffprobe.exe 放入工具目录下的 bin 文件夹。");
    }

    private static string[] ListDirectories(string folder, string pattern)
    {
        try { return Directory.GetDirectories(folder, pattern); }
        catch (IOException) { return new string[0]; }
        catch (UnauthorizedAccessException) { return new string[0]; }
    }

    internal static Output ProcessFile(string engine, string input, string outputFolder,
        IProgress<Status> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string model = Path.Combine(AppFolder, @"models\ggml-small-q5_1.bin");
        if (!File.Exists(model) || new FileInfo(model).Length != 190085487)
            throw new InvalidOperationException("Whisper 模型缺失或不完整。请把 ggml-small-q5_1.bin 放回工具的 models 文件夹。");
        Directory.CreateDirectory(outputFolder);
        string probe = Run(Path.Combine(engine, "ffprobe.exe"), AppFolder,
            new[] { "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=index:format=duration",
                "-of", "default=noprint_wrappers=1", input }, cancel, null);
        if (!Regex.IsMatch(probe, @"(?m)^index=\d+"))
            throw new InvalidOperationException("这个文件没有可读取的音轨。");
        var durationMatch = Regex.Match(probe, @"(?m)^duration=([\d.]+)");
        double duration;
        if (!durationMatch.Success || !double.TryParse(durationMatch.Groups[1].Value,
            NumberStyles.Float, Invariant, out duration)) duration = 0;

        var work = Path.Combine(AppFolder, ".work", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            double position = 0;
            string speed = "";
            if (progress != null) progress.Report(new Status { Position = 0, Duration = duration, Speed = "" });
            Run(Path.Combine(engine, "ffmpeg.exe"), work,
                new[] { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", "-progress", "pipe:1",
                    "-i", input, "-map", "0:a:0", "-vn", "-sn", "-dn", "-af",
                    "aresample=16000,aformat=channel_layouts=mono,whisper=model=../../models/ggml-small-q5_1.bin:language=zh:queue=29:use_gpu=true:destination=raw.srt:format=srt",
                    "-f", "null", "-" }, cancel, line =>
                {
                    long microseconds;
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                        long.TryParse(line.Substring(12), NumberStyles.Integer, Invariant, out microseconds))
                        position = Math.Max(position, microseconds / 1000000.0);
                    else if (line.StartsWith("speed=", StringComparison.Ordinal)) speed = line.Substring(6).Trim();
                    else if (line.StartsWith("progress=", StringComparison.Ordinal) && progress != null)
                        progress.Report(new Status { Position = position, Duration = duration, Speed = speed });
                });
            cancel.ThrowIfCancellationRequested();
            string rawFile = Path.Combine(work, "raw.srt");
            if (!File.Exists(rawFile)) throw new InvalidOperationException("转录引擎没有输出字幕。");
            return Export(File.ReadAllText(rawFile), outputFolder, Path.GetFileNameWithoutExtension(input), duration);
        }
        finally
        {
            DeleteIfPresent(Path.Combine(work, "raw.srt"));
            try { Directory.Delete(work); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Output Export(string raw, string folder, string name, double duration)
    {
        var srt = new StringBuilder();
        var txt = new StringBuilder();
        double previous = 0;
        int count = 0;
        foreach (Match match in Cue.Matches(raw))
        {
            double start = ParseTime(match.Groups["start"].Value);
            double end = ParseTime(match.Groups["end"].Value);
            if (duration > 0) end = Math.Min(end, duration);
            if (end <= start || start < previous) continue;
            string line = Regex.Replace(match.Groups["text"].Value.Trim(), @"\r?\n", " ");
            line = Strings.StrConv(line, VbStrConv.SimplifiedChinese, 2052);
            if (!Regex.IsMatch(line, @"[\p{L}\p{N}]") || Noise.IsMatch(line)) continue;
            previous = start;
            srt.AppendLine((++count).ToString(Invariant));
            srt.AppendLine(FormatTime(start, true) + " --> " + FormatTime(end, true));
            srt.AppendLine(line).AppendLine();
            txt.AppendLine("[" + FormatTime(start, false) + "] " + line);
        }
        if (count == 0) throw new InvalidOperationException("没有识别到可导出的语音。");

        string basePath = Path.Combine(folder, name);
        for (int suffix = 2; File.Exists(basePath + ".srt") || File.Exists(basePath + ".txt"); suffix++)
            basePath = Path.Combine(folder, name + " (" + suffix + ")");
        var encoding = new UTF8Encoding(true);
        string temp = Path.Combine(folder, ".transcript-" + Guid.NewGuid().ToString("N"));
        bool movedSrt = false;
        try
        {
            File.WriteAllText(temp + ".srt", srt.ToString(), encoding);
            File.WriteAllText(temp + ".txt", txt.ToString(), encoding);
            File.Move(temp + ".srt", basePath + ".srt");
            movedSrt = true;
            File.Move(temp + ".txt", basePath + ".txt");
        }
        catch
        {
            if (movedSrt) DeleteIfPresent(basePath + ".srt");
            throw;
        }
        finally
        {
            DeleteIfPresent(temp + ".srt");
            DeleteIfPresent(temp + ".txt");
        }
        return new Output { Srt = basePath + ".srt", Count = count };
    }

    private static void DeleteIfPresent(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static double ParseTime(string value)
    {
        var parts = value.Replace(',', '.').Split(':');
        return int.Parse(parts[0], Invariant) * 3600 + int.Parse(parts[1], Invariant) * 60 +
            double.Parse(parts[2], Invariant);
    }

    internal static string FormatTime(double seconds, bool fraction)
    {
        var time = TimeSpan.FromMilliseconds(Math.Round(Math.Max(seconds, 0) * 1000));
        string whole = string.Format(Invariant, "{0:00}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds);
        return fraction ? whole + time.ToString(@"\,fff", Invariant) : whole;
    }

    private static string Run(string executable, string workingDirectory, string[] args,
        CancellationToken cancel, Action<string> onOutput)
    {
        cancel.ThrowIfCancellationRequested();
        var output = new StringBuilder();
        var errors = new Queue<string>();
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo(executable, string.Join(" ", args.Select(Quote)))
            {
                WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;
                if (onOutput != null) onOutput(e.Data);
                else output.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;
                if (errors.Count == 15) errors.Dequeue();
                errors.Enqueue(e.Data);
            };
            process.Start();
            using (cancel.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }))
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
            }
            cancel.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new InvalidOperationException("处理失败（退出码 " + process.ExitCode +
                    "）。\r\n" + string.Join(Environment.NewLine, errors));
        }
        return output.ToString();
    }

    private static string Quote(string argument)
    {
        // Windows doubles backslashes directly before a quote or the closing delimiter.
        return "\"" + Regex.Replace(argument, @"(\\*)(""|$)", "$1$1$2").Replace("\"", "\\\"") + "\"";
    }
}
