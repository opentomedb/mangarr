using System;
using NzbDrone.Common.Disk;
using NzbDrone.Common.EnvironmentInfo;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace NzbDrone.Core.MediaCover
{
    public interface IImageResizer
    {
        void Resize(string source, string destination, int height);

        // 2026-11-28 (the cover review): true when the file is a portrait or square image at least 150 px tall --
        // what a book cover looks like. Google answered four volumes' poster-size URLs with an 800x128 white
        // strip and Open Library served a 60x40 "no image" placeholder; MediaCoverService deletes such a file.
        bool IsCoverShaped(string path);
    }

    public class ImageResizer : IImageResizer
    {
        private readonly IDiskProvider _diskProvider;
        private readonly bool _enabled;

        public ImageResizer(IDiskProvider diskProvider, IPlatformInfo platformInfo)
        {
            _diskProvider = diskProvider;

            _enabled = true;

            // Thumbnails don't need super high quality
            SixLabors.ImageSharp.Configuration.Default.ImageFormatsManager.SetEncoder(JpegFormat.Instance, new JpegEncoder
            {
                Quality = 92
            });
        }

        public static bool IsCoverShape(int width, int height)
        {
            return height >= 150 && width <= height;
        }

        public bool IsCoverShaped(string path)
        {
            try
            {
                var info = Image.Identify(path);
                return info != null && IsCoverShape(info.Width, info.Height);
            }
            catch (Exception)
            {
                return false;   // not an image at all (an HTML error page saved as .jpg): not a cover either
            }
        }

        public void Resize(string source, string destination, int height)
        {
            if (!_enabled)
            {
                return;
            }

            try
            {
                using var image = Image.Load(source);
                image.Mutate(x => x.Resize(0, height));
                image.Save(destination);
            }
            catch
            {
                if (_diskProvider.FileExists(destination))
                {
                    _diskProvider.DeleteFile(destination);
                }

                throw;
            }
        }
    }
}
