using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Moonsplice.Core
{
    public class FFmpegWrapper
    {
        private readonly string _ffmpegPath;
        private readonly string _ffprobePath;

        public event EventHandler<ProgressEventArgs>? ProgressChanged;

        public FFmpegWrapper(string ffmpegPath = "ffmpeg.exe", string ffprobePath = "ffprobe.exe")
        {
            _ffmpegPath = ffmpegPath;
            _ffprobePath = ffprobePath;
        }

        /// <summary>
        /// Concatenate videos with fade to black transitions
        /// </summary>
        /// <summary>
        /// Concatenate videos with fade to black transitions between clips
        /// </summary>
        public async Task<bool> ConcatenateWithFadeToBlackAsync(string[] inputPaths, string outputPath, double fadeDuration = 0.5)
        {
            if (inputPaths.Length == 0) return false;
            if (inputPaths.Length == 1)
            {
                File.Copy(inputPaths[0], outputPath, true);
                return true;
            }

            try
            {
                // Get duration of each video to calculate fade positions
                var durations = new List<double>();
                foreach (var path in inputPaths)
                {
                    var info = await GetVideoInfoAsync(path);
                    if (info == null) return false;
                    durations.Add(info.Duration.TotalSeconds);
                }

                // Build filter: fade out at END of each clip (except last), fade in at START of each clip (except first)
                var filterParts = new List<string>();

                for (int i = 0; i < inputPaths.Length; i++)
                {
                    var duration = durations[i];

                    if (i == 0)
                    {
                        // First clip: only fade out at end
                        var fadeOutStart = duration - fadeDuration;
                        filterParts.Add($"[{i}:v]fade=t=out:st={fadeOutStart}:d={fadeDuration}[v{i}]");
                    }
                    else if (i == inputPaths.Length - 1)
                    {
                        // Last clip: only fade in at start
                        filterParts.Add($"[{i}:v]fade=t=in:st=0:d={fadeDuration}[v{i}]");
                    }
                    else
                    {
                        // Middle clips: fade in at start AND fade out at end
                        var fadeOutStart = duration - fadeDuration;
                        filterParts.Add($"[{i}:v]fade=t=in:st=0:d={fadeDuration},fade=t=out:st={fadeOutStart}:d={fadeDuration}[v{i}]");
                    }
                }

                // Concatenate all faded clips
                var concatInputs = string.Join("", Enumerable.Range(0, inputPaths.Length).Select(i => $"[v{i}]"));
                var filterComplex = string.Join(";", filterParts) + $";{concatInputs}concat=n={inputPaths.Length}:v=1:a=0[outv]";

                var arguments = $"-i \"{string.Join("\" -i \"", inputPaths)}\" " +
                               $"-filter_complex \"{filterComplex}\" " +
                               $"-map \"[outv]\" -c:v libx264 -preset fast -crf 18 \"{outputPath}\"";

                return await RunFFmpegAsync(arguments);
            }
            catch
            {
                return false;
            }
        }
        /// <summary>
        /// Concatenate videos with crossfade transitions
        /// </summary>
        public async Task<bool> ConcatenateWithCrossfadeAsync(string[] inputPaths, string outputPath, double fadeDuration = 1.0)
        {
            if (inputPaths.Length < 2)
                return await ConcatenateVideosAsync(inputPaths, outputPath);

            try
            {
                // Get duration of each video
                var durations = new List<double>();
                foreach (var path in inputPaths)
                {
                    var info = await GetVideoInfoAsync(path);
                    if (info == null) return false;
                    durations.Add(info.Duration.TotalSeconds);
                }

                // Build xfade filter chain
                var filters = new List<string>();
                string currentStream = "[0:v]";

                for (int i = 0; i < inputPaths.Length - 1; i++)
                {
                    // Calculate offset: start crossfade fadeDuration seconds before end of current clip
                    double offset = durations[i] - fadeDuration;

                    // Clamp to valid range
                    if (offset < 0) offset = 0;

                    string nextStream = i == inputPaths.Length - 2 ? "[outv]" : $"[v{i}]";

                    // xfade transition
                    filters.Add($"{currentStream}[{i + 1}:v]xfade=transition=fade:duration={fadeDuration:F3}:offset={offset:F3}{nextStream}");

                    currentStream = nextStream;
                }

                var filterComplex = string.Join(";", filters);

                // Build input arguments
                var inputArgs = string.Join(" ", inputPaths.Select(p => $"-i \"{p}\""));

                var arguments = $"{inputArgs} -filter_complex \"{filterComplex}\" -map \"[outv]\" -c:v libx264 -preset fast -crf 18 -c:a aac -b:a 192k \"{outputPath}\"";

                return await RunFFmpegAsync(arguments);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Crossfade concatenation failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Get video metadata (duration, resolution, codec info)
        /// </summary>
        public async Task<VideoInfo?> GetVideoInfoAsync(string inputPath)
        {
            if (!File.Exists(inputPath))
                throw new FileNotFoundException("Video file not found", inputPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = _ffprobePath,
                Arguments = $"-v error -show_entries format=duration:stream=width,height,r_frame_rate,codec_name -of default=noprint_wrappers=1 \"{inputPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null) return null;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            return ParseVideoInfo(output);
        }

        /// <summary>
        /// Extract a segment from video (lossless stream copy)
        /// </summary>
        public async Task<bool> ExtractSegmentAsync(string inputPath, string outputPath, TimeSpan startTime, TimeSpan endTime)
        {
            var duration = endTime - startTime;

            var arguments = $"-ss {FormatTime(startTime)} -i \"{inputPath}\" -t {FormatTime(duration)} -c copy -avoid_negative_ts make_zero \"{outputPath}\"";

            return await RunFFmpegAsync(arguments);
        }

        /// <summary>
        /// Crop a region out of the video (requires re-encode)
        /// </summary>
        public async Task<bool> CropAsync(string inputPath, string outputPath, int width, int height, int x, int y)
        {
            var arguments = $"-y -i \"{inputPath}\" -vf \"crop={width}:{height}:{x}:{y}\" " +
                            $"-c:v libx264 -preset fast -crf 18 -c:a copy \"{outputPath}\"";

            return await RunFFmpegAsync(arguments);
        }

        /// <summary>
        /// Concatenate multiple video files into one
        /// </summary>
        public async Task<bool> ConcatenateVideosAsync(string[] inputPaths, string outputPath)
        {
            // Create temporary file list for FFmpeg concat demuxer
            var listFile = Path.GetTempFileName();
            try
            {
                await File.WriteAllLinesAsync(listFile, 
                    Array.ConvertAll(inputPaths, path => $"file '{path.Replace("'", "'\\''")}'"));

                var arguments = $"-f concat -safe 0 -i \"{listFile}\" -c copy \"{outputPath}\"";
                return await RunFFmpegAsync(arguments);
            }
            finally
            {
                if (File.Exists(listFile))
                    File.Delete(listFile);
            }
        }

        /// <summary>
        /// Extract a single frame as thumbnail
        /// </summary>
        // In FFmpegWrapper.cs - update ExtractThumbnailAsync
        public async Task<bool> ExtractThumbnailAsync(string inputPath, string outputPath, TimeSpan timestamp)
        {
            // Use higher quality settings and force keyframe seeking
            var arguments = $"-ss {FormatTime(timestamp)} -i \"{inputPath}\" -vframes 1 -q:v 1 -f image2 \"{outputPath}\"";
            return await RunFFmpegAsync(arguments);
        }

        /// <summary>
        /// Get exact frame count for frame-accurate seeking
        /// </summary>
        public async Task<int> GetFrameCountAsync(string inputPath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _ffprobePath,
                Arguments = $"-v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of csv=p=0 \"{inputPath}\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null) return 0;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            return int.TryParse(output.Trim(), out var count) ? count : 0;
        }

        private async Task<bool> RunFFmpegAsync(string arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                Arguments = arguments,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null) return false;

            // FFmpeg outputs progress to stderr
            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data != null)
                    ParseProgress(e.Data);
            };

            process.BeginErrorReadLine();
            await process.WaitForExitAsync();

            return process.ExitCode == 0;
        }

        private void ParseProgress(string line)
        {
            // Example: frame= 1234 fps=120 q=-1.0 size= 45678kB time=00:01:23.45 bitrate=1234.5kbits/s speed=4.5x
            var timeMatch = Regex.Match(line, @"time=(\d{2}):(\d{2}):(\d{2}\.\d{2})");
            if (timeMatch.Success)
            {
                var hours = int.Parse(timeMatch.Groups[1].Value);
                var minutes = int.Parse(timeMatch.Groups[2].Value);
                var seconds = double.Parse(timeMatch.Groups[3].Value);

                var currentTime = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
                ProgressChanged?.Invoke(this, new ProgressEventArgs(currentTime));
            }
        }

        private VideoInfo? ParseVideoInfo(string output)
        {
            var info = new VideoInfo();
            var lines = output.Split('\n');

            foreach (var line in lines)
            {
                var parts = line.Split('=');
                if (parts.Length != 2) continue;

                var key = parts[0].Trim();
                var value = parts[1].Trim();

                switch (key)
                {
                    case "duration":
                        if (double.TryParse(value, out var seconds))
                            info.Duration = TimeSpan.FromSeconds(seconds);
                        break;
                    case "width":
                        if (int.TryParse(value, out var width))
                            info.Width = width;
                        break;
                    case "height":
                        if (int.TryParse(value, out var height))
                            info.Height = height;
                        break;
                    case "r_frame_rate":
                        info.FrameRate = ParseFrameRate(value);
                        break;
                    case "codec_name":
                        info.CodecName = value;
                        break;
                }
            }

            return info.Duration > TimeSpan.Zero ? info : null;
        }

        private double ParseFrameRate(string frameRate)
        {
            var parts = frameRate.Split('/');
            if (parts.Length == 2 && 
                double.TryParse(parts[0], out var numerator) && 
                double.TryParse(parts[1], out var denominator) &&
                denominator > 0)
            {
                return numerator / denominator;
            }
            return 30.0; // Default fallback
        }

        private string FormatTime(TimeSpan time)
        {
            return $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds:D3}";
        }
    }

    public class VideoInfo
    {
        public TimeSpan Duration { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double FrameRate { get; set; }
        public string CodecName { get; set; } = string.Empty;
    }

    public class ProgressEventArgs : EventArgs
    {
        public TimeSpan CurrentTime { get; }

        public ProgressEventArgs(TimeSpan currentTime)
        {
            CurrentTime = currentTime;
        }
    }
}
