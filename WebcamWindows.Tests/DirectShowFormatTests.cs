using System;
using System.Runtime.InteropServices;
using DirectShowLib;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class DirectShowFormatTests
    {
        [Fact]
        public void RejectsNullOrTruncatedFormatBlocks()
        {
            var nullFormat = new AMMediaType
            {
                formatType = FormatType.VideoInfo,
                formatSize = Marshal.SizeOf<VideoInfoHeader>()
            };
            Assert.Null(MainForm.TryReadVideoFormat(nullFormat));

            IntPtr format = Marshal.AllocHGlobal(8);
            try
            {
                var truncated = new AMMediaType
                {
                    formatType = FormatType.VideoInfo,
                    formatPtr = format,
                    formatSize = 8
                };
                Assert.Null(MainForm.TryReadVideoFormat(truncated));
            }
            finally
            {
                Marshal.FreeHGlobal(format);
            }
        }

        [Theory]
        [InlineData(640, -480, 333333, 640, 480)]
        [InlineData(20000, 480, 333333, 0, 0)]
        [InlineData(16384, 16384, 333333, 0, 0)]
        public void ValidatesDimensionsAndNormalizesVideoHeight(
            int width, int height, long averageFrameTime, int expectedWidth, int expectedHeight)
        {
            var header = new VideoInfoHeader
            {
                AvgTimePerFrame = averageFrameTime,
                BmiHeader = new BitmapInfoHeader
                {
                    Width = width,
                    Height = height
                }
            };
            int size = Marshal.SizeOf<VideoInfoHeader>();
            IntPtr format = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(header, format, false);
                var mediaType = new AMMediaType
                {
                    formatType = FormatType.VideoInfo,
                    formatPtr = format,
                    formatSize = size
                };
                VideoFormat? result = MainForm.TryReadVideoFormat(mediaType);
                if (expectedWidth == 0)
                {
                    Assert.Null(result);
                    return;
                }

                Assert.True(result.HasValue);
                Assert.Equal(expectedWidth, result.Value.Width);
                Assert.Equal(expectedHeight, result.Value.Height);
                Assert.InRange(result.Value.FrameRate, 29.9, 30.1);
            }
            finally
            {
                Marshal.DestroyStructure<VideoInfoHeader>(format);
                Marshal.FreeHGlobal(format);
            }
        }
    }
}
