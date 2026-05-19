using System;
using System.Windows.Media.Imaging;

namespace Moonsplice.Models
{
    public class VideoSegment
    {
        public int Id { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        public BitmapImage? Thumbnail { get; set; }

        public TimeSpan Duration => EndTime - StartTime;

        public string DurationFormatted => FormatTime(Duration);
        public string TimeRangeFormatted => $"{FormatTime(StartTime)} ~ {FormatTime(EndTime)}";

        private string FormatTime(TimeSpan time)
        {
            return $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds / 10:D2}";
        }

        public VideoSegment Clone()
        {
            return new VideoSegment
            {
                Id = Id,
                StartTime = StartTime,
                EndTime = EndTime,
                Thumbnail = Thumbnail
            };
        }
    }
}
