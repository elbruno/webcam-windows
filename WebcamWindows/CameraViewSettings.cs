using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebcamWindows
{
    internal sealed record CameraViewSettings
    {
        public double X { get; init; }
        public double Y { get; init; }
        public double Width { get; init; } = 1;
        public double Height { get; init; } = 1;
        public double PreviewFrameRate { get; init; } = 30;
        [JsonIgnore]
        public bool IsFullFrame => X == 0 && Y == 0 && Width == 1 && Height == 1;

        public CameraViewSettings Validate()
        {
            if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) ||
                !double.IsFinite(Height) || Width <= 0 || Height <= 0)
                throw new InvalidDataException("A camera focus area must have finite coordinates and positive dimensions.");
            if (!double.IsFinite(PreviewFrameRate) || PreviewFrameRate < 1 || PreviewFrameRate > 120)
                throw new InvalidDataException("Preview frame rate must be between 1 and 120 FPS.");
            double width = Math.Min(1, Width);
            double height = Math.Min(1, Height);
            return this with { X = Math.Clamp(X, 0, 1 - width), Y = Math.Clamp(Y, 0, 1 - height),
                Width = width, Height = height };
        }

        public Rectangle SourceRectangle(Size source)
        {
            if (source.Width <= 0 || source.Height <= 0)
                return Rectangle.Empty;
            int width = Math.Clamp((int)Math.Round(Width * source.Width), 1, source.Width);
            int height = Math.Clamp((int)Math.Round(Height * source.Height), 1, source.Height);
            int left = Math.Clamp((int)Math.Floor(X * source.Width), 0, source.Width - width);
            int top = Math.Clamp((int)Math.Floor(Y * source.Height), 0, source.Height - height);
            return new Rectangle(left, top, width, height);
        }

        public static Rectangle ImageBounds(Size client, Size image)
        {
            if (client.Width <= 0 || client.Height <= 0 || image.Width <= 0 || image.Height <= 0)
                return Rectangle.Empty;
            double scale = Math.Min((double)client.Width / image.Width, (double)client.Height / image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            return new Rectangle((client.Width - width) / 2, (client.Height - height) / 2, width, height);
        }

        public CameraViewSettings Select(Rectangle selection, Rectangle image)
        {
            Rectangle clipped = Rectangle.Intersect(selection, image);
            if (clipped.Width <= 0 || clipped.Height <= 0)
                throw new ArgumentException("Select an area inside the camera image.", nameof(selection));
            return (this with
            {
                X = X + (double)(clipped.X - image.X) / image.Width * Width,
                Y = Y + (double)(clipped.Y - image.Y) / image.Height * Height,
                Width = (double)clipped.Width / image.Width * Width,
                Height = (double)clipped.Height / image.Height * Height
            }).Validate();
        }

        public CameraViewSettings Zoom(double factor, double anchorX, double anchorY, Size source)
        {
            if (!double.IsFinite(factor) || factor <= 0 || source.Width <= 0 || source.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(factor));
            anchorX = Math.Clamp(anchorX, 0, 1);
            anchorY = Math.Clamp(anchorY, 0, 1);
            double currentWidth = Math.Max(Width, 1d / source.Width);
            double currentHeight = Math.Max(Height, 1d / source.Height);
            double minimumFactor = Math.Max(1d / source.Width / currentWidth, 1d / source.Height / currentHeight);
            double maximumFactor = Math.Min(1 / currentWidth, 1 / currentHeight);
            factor = Math.Clamp(factor, minimumFactor, Math.Max(minimumFactor, maximumFactor));
            double width = Math.Min(1, currentWidth * factor);
            double height = Math.Min(1, currentHeight * factor);
            return (this with { X = Math.Min(X, 1 - currentWidth) + (currentWidth - width) * anchorX,
                Y = Math.Min(Y, 1 - currentHeight) + (currentHeight - height) * anchorY,
                Width = width, Height = height }).Validate();
        }

        public static Dictionary<string, CameraViewSettings> Read(JsonElement root)
        {
            var result = new Dictionary<string, CameraViewSettings>(StringComparer.OrdinalIgnoreCase);
            if (!root.TryGetProperty("CameraViews", out JsonElement views))
                return result;
            if (views.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("CameraViews must contain per-device view settings.");
            foreach (JsonProperty property in views.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name) || result.Count >= 64)
                    throw new InvalidDataException("CameraViews contains an invalid device ID or too many saved devices.");
                var settings = property.Value.Deserialize<CameraViewSettings>();
                result.Add(property.Name, (settings ?? throw new InvalidDataException("Camera view settings cannot be null.")).Validate());
            }
            return result;
        }
    }

    // At most three bitmaps: worker, pending, and UI. A checked-out bitmap is never reused.
    internal sealed class CameraBitmapPool : IDisposable
    {
        private readonly object sync = new object();
        private readonly HashSet<Bitmap> owned = new HashSet<Bitmap>();
        private readonly List<Bitmap> available = new List<Bitmap>();
        private bool disposed;
        private long allocations;
        public long Allocations { get { lock (sync) return allocations; } }

        public Bitmap Rent(Size size, PixelFormat format)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                for (int i = available.Count - 1; i >= 0; i--)
                {
                    Bitmap bitmap = available[i];
                    available.RemoveAt(i);
                    if (bitmap.Size == size && bitmap.PixelFormat == format)
                        return bitmap;
                    owned.Remove(bitmap);
                    bitmap.Dispose();
                }
                if (owned.Count >= 3)
                    return null;
                var created = new Bitmap(size.Width, size.Height, format);
                owned.Add(created);
                allocations++;
                return created;
            }
        }

        public void Return(Bitmap bitmap)
        {
            if (bitmap == null) return;
            lock (sync)
            {
                if (!owned.Contains(bitmap) || available.Contains(bitmap))
                    throw new InvalidOperationException("The display bitmap was returned to the wrong owner or returned twice.");
                if (disposed)
                {
                    owned.Remove(bitmap);
                    bitmap.Dispose();
                }
                else available.Add(bitmap);
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                disposed = true;
                foreach (Bitmap bitmap in available)
                {
                    owned.Remove(bitmap);
                    bitmap.Dispose();
                }
                available.Clear();
            }
        }
    }
}
