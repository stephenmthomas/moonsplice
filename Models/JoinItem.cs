using System;
using System.Windows.Media.Imaging;
using Moonsplice.Core;

namespace Moonsplice.Models
{
    public class JoinItem
    {
        public int Id { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public TimeSpan Duration { get; set; }
        public TimeSpan TrimStart { get; set; }
        public TimeSpan TrimEnd { get; set; }
        public double FrameRate { get; set; } = 30.0;
        public int Width { get; set; }
        public int Height { get; set; }
        public BitmapImage? Thumbnail { get; set; }

        public TimeSpan TrimmedDuration => TrimEnd - TrimStart;

        public string DurationFormatted => FormatTime(TrimmedDuration);
        public string TotalDurationFormatted => FormatTime(Duration);
        public string TrimRangeFormatted => $"{FormatTime(TrimStart)} ~ {FormatTime(TrimEnd)}";

        private string FormatTime(TimeSpan time)
        {
            return $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds / 10:D2}";
        }

        public JoinItem Clone()
        {
            return new JoinItem
            {
                Id = Id,
                FilePath = FilePath,
                FileName = FileName,
                Duration = Duration,
                TrimStart = TrimStart,
                TrimEnd = TrimEnd,
                FrameRate = FrameRate,
                Width = Width,
                Height = Height,
                Thumbnail = Thumbnail
            };
        }
    }
}
